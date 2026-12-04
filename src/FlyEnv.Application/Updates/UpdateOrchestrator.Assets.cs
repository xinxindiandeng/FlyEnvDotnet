using System.Globalization;
using System.Text.Json;
using FlyEnv.Application.Events;
using FlyEnv.Application.Json;
using FlyEnv.Application.Logging;
using FlyEnv.Application.Orchestration;
using FlyEnv.Application.Snapshot;
using FlyEnv.Core.Errors;
using FlyEnv.Core.Events;
using FlyEnv.Core.Lifecycle;
using FlyEnv.Core.Localization;
using FlyEnv.Core.ModuleContracts;
using FlyEnv.Core.PackageContracts;
using FlyEnv.Infrastructure.Platform;
using FlyEnv.Infrastructure.Storage;

namespace FlyEnv.Application.Updates;

/// <summary>
/// 更新编排器——L1 资产原子替换分部（A8 / 验收 P5-2）：
/// 结构校验 → staging 复制 → 备份回滚点 → 同卷原子切换 → 失败恢复备份；
/// 语言包内存态注册秒级生效。目录约定与入口校验辅助随本分部。
/// </summary>
public sealed partial class UpdateOrchestrator
{
    /// <inheritdoc />
    public async Task<OperationResult> ApplyL1Async(AssetPackage package, CancellationToken ct)
    {
        if (!Directory.Exists(package.SourceDir))
            return OperationResult.Fail(InvalidAsset(string.Format(
                CultureInfo.CurrentCulture, "source directory missing: {0}", package.SourceDir)));

        // 结构校验（切换前，失败不动目标目录）：语言包须可解析为字符串字典；
        // manifest 须含字符串数组 modules（对齐 ModuleHostClient.CollectModules 约定）。
        var entryPath = package.EntryFile is null ? null : Path.Combine(package.SourceDir, package.EntryFile);
        if (entryPath is not null)
        {
            var error = ValidateEntry(package.Kind, entryPath);
            if (error is not null)
                return OperationResult.Fail(error);
        }

        var target = TargetDir(package.Kind);
        var staging = target + ".staging";
        var backup = target + ".bak";
        try
        {
            // staging 复制 → 备份旧目录（回滚点）→ 原子切换（同卷 Directory.Move）。
            if (Directory.Exists(staging))
                Directory.Delete(staging, recursive: true);
            CopyDirectory(package.SourceDir, staging);

            var hadOld = Directory.Exists(target);
            if (hadOld)
            {
                if (Directory.Exists(backup))
                    Directory.Delete(backup, recursive: true); // 只留最近一个回滚点。
                Directory.Move(target, backup);
            }

            try
            {
                Directory.Move(staging, target);

                // 内存态应用（语言包）：键值语义级失败（如 null 值）→ 恢复备份。
                if (package.Kind == AssetKind.LanguagePack && entryPath is not null)
                    RegisterLanguagePack(entryPath, package.Culture);
            }
            catch
            {
                // 回滚：新目录摘除 + 备份复位（原子性验收 P5-2）。
                if (Directory.Exists(target))
                    Directory.Delete(target, recursive: true);
                if (hadOld && Directory.Exists(backup))
                    Directory.Move(backup, target);
                throw;
            }
        }
        catch (Exception ex)
        {
            if (Directory.Exists(staging))
                Directory.Delete(staging, recursive: true);
            return OperationResult.Fail(new ErrorEnvelope
            {
                Code = new ErrorCode("app.update.assetApplyFailed"),
                Message = string.Format(CultureInfo.CurrentCulture, ApplicationStrings.AssetApplyFailed, ex.Message),
            });
        }

        await _events.PublishAsync(new AssetReplaced
        {
            Kind = package.Kind.ToString(),
            TargetDir = target,
            Version = NextVersion(),
        }, ct).ConfigureAwait(false);
        await _audit.RecordAsync(new AuditEvent
        {
            Category = AuditCategory.ConfigHotReload,
            Action = "ApplyL1",
            Detail = string.Format(CultureInfo.CurrentCulture, "{0} -> {1}", package.Kind, target),
        }, CancellationToken.None).ConfigureAwait(false);
        return OperationResult.Ok();
    }

    /// <summary>资产目标目录约定（assets/{kind}；调用方不可指定，防路径逃逸）。</summary>
    private string TargetDir(AssetKind kind) => kind switch
    {
        AssetKind.LanguagePack => _paths.Resolve(Path.Combine("assets", "lang")),
        AssetKind.Theme => _paths.Resolve(Path.Combine("assets", "theme")),
        AssetKind.DeclarativeManifest => _paths.Resolve(Path.Combine("assets", "manifest")),
        _ => throw new ArgumentOutOfRangeException(nameof(kind)),
    };

    /// <summary>结构校验入口文件；null=通过。</summary>
    private static ErrorEnvelope? ValidateEntry(AssetKind kind, string entryPath)
    {
        if (!File.Exists(entryPath))
            return InvalidAsset("entry file missing: " + Path.GetFileName(entryPath));
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(entryPath));
            if (kind == AssetKind.DeclarativeManifest)
            {
                // manifest 结构：根对象含 modules 字符串数组（CollectModules 同约定）。
                if (doc.RootElement.ValueKind != JsonValueKind.Object
                    || !doc.RootElement.TryGetProperty("modules", out var modules)
                    || modules.ValueKind != JsonValueKind.Array
                    || modules.EnumerateArray().Any(e => e.ValueKind != JsonValueKind.String))
                    return InvalidAsset("manifest must contain a string array 'modules'");
            }
            else
            {
                // 语言包结构：平铺字符串字典（null 值在此放行，注册阶段语义校验兜底回滚）。
                if (doc.RootElement.ValueKind != JsonValueKind.Object)
                    return InvalidAsset("language pack must be a flat JSON object");
            }
            return null;
        }
        catch (JsonException ex)
        {
            return InvalidAsset("invalid JSON: " + ex.Message);
        }
    }

    /// <summary>注册语言包条目进 StringCatalog（幂等覆盖，秒级生效）。</summary>
    private static void RegisterLanguagePack(string entryPath, string? culture)
    {
        var entries = JsonSerializer.Deserialize<Dictionary<string, string>>(
            File.ReadAllText(entryPath), ApplicationJsonContext.Default.DictionaryStringString);
        foreach (var (key, value) in entries ?? new Dictionary<string, string>())
            StringCatalog.Register(key, value, culture ?? StringCatalog.DefaultCulture); // null 值抛 → 上层回滚。
    }

    /// <summary>递归复制目录（staging 准备）。</summary>
    private static void CopyDirectory(string source, string destination)
    {
        Directory.CreateDirectory(destination);
        foreach (var file in Directory.EnumerateFiles(source))
            File.Copy(file, Path.Combine(destination, Path.GetFileName(file)), overwrite: true);
        foreach (var dir in Directory.EnumerateDirectories(source))
            CopyDirectory(dir, Path.Combine(destination, Path.GetFileName(dir)));
    }

    /// <summary>构造资产无效错误。</summary>
    private static ErrorEnvelope InvalidAsset(string reason) => new()
    {
        Code = new ErrorCode("app.update.assetInvalid"),
        Message = string.Format(CultureInfo.CurrentCulture, ApplicationStrings.AssetInvalid, reason),
    };
}
