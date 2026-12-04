using System.Globalization;
using FlyEnv.Core.Errors;
using FlyEnv.Infrastructure.Platform;

namespace FlyEnv.Application.Updates;

/// <summary>
/// 核心更新器契约（A8 L4 / P5 步骤 3）。
/// 将新核心包原子替换为当前运行核心目录，并保留 .bak 回滚点。
/// 抽象自 Velopack 安装：本实现为文件系统级 staging 切换（同 L1 原子模式），
/// 组合根可替换为 Velopack 实际安装（不阻塞 A8 编排，P12 依赖倒置）。
/// </summary>
public interface ICoreUpdater
{
    /// <summary>
    /// 安装新核心包：校验源 → staging 复制 → 旧目录 .bak 备份 → 原子切换 →
    /// 写版本标记。任一环节失败恢复 .bak（旧核心原样保留）。
    /// </summary>
    /// <param name="pkg">核心包描述。</param>
    /// <param name="ct">取消令牌。</param>
    /// <returns>成功=新核心版本；失败=旧核心保留。</returns>
    Task<OperationResult<string>> InstallAsync(CorePackage pkg, CancellationToken ct);

    /// <summary>当前运行核心版本（读版本标记；无则 "?"）。</summary>
    string CurrentVersion();
}

/// <summary>
/// 文件系统核心更新器（I 层路径 + 目录原子切换）。
/// core 目录约定：{runpath}/core（当前核心）；staging="{core}.new"；回滚点="{core}.bak"。
/// 与 L1 资产替换同构（staging + 同卷 Directory.Move 原子、单 .bak 回滚点）。
/// </summary>
public sealed class FileSystemCoreUpdater : ICoreUpdater
{
    private readonly string _target;
    private readonly string _staging;
    private readonly string _backup;
    private readonly string _versionFile;

    /// <summary>构造核心更新器（core 目录经路径配置解析）。</summary>
    /// <param name="paths">路径配置（core 目录约定）。</param>
    public FileSystemCoreUpdater(IPathConfiguration paths)
    {
        _target = paths.Resolve("core");
        _staging = _target + ".new";
        _backup = _target + ".bak";
        _versionFile = Path.Combine(_target, "version.txt");
    }

    /// <inheritdoc />
    public string CurrentVersion()
        => File.Exists(_versionFile) ? File.ReadAllText(_versionFile).Trim() : "?";

    /// <inheritdoc />
    public async Task<OperationResult<string>> InstallAsync(CorePackage pkg, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(pkg.NewVersion) || !Directory.Exists(pkg.SourceDir))
            return Fail("app.update.coreInvalid", "source directory missing: " + pkg.SourceDir);

        // 入口校验（切换前，失败不动旧核心；fail-closed）。
        if (pkg.EntryFile is not null)
        {
            var entry = Path.Combine(pkg.SourceDir, pkg.EntryFile);
            if (!File.Exists(entry))
                return Fail("app.update.coreInvalid", "entry file missing: " + pkg.EntryFile);
        }

        try
        {
            // staging 复制 → 旧目录 .bak 备份 → 原子切换（同卷 Directory.Move）。
            if (Directory.Exists(_staging))
                Directory.Delete(_staging, recursive: true);
            CopyDirectory(pkg.SourceDir, _staging);

            var hadOld = Directory.Exists(_target);
            if (hadOld)
            {
                if (Directory.Exists(_backup))
                    Directory.Delete(_backup, recursive: true); // 只留最近一个回滚点。
                Directory.Move(_target, _backup);
            }

            try
            {
                Directory.Move(_staging, _target);
                await File.WriteAllTextAsync(_versionFile, pkg.NewVersion, ct).ConfigureAwait(false);
                return OperationResult<string>.Ok(pkg.NewVersion);
            }
            catch
            {
                // 回滚：新目录摘除 + 备份复位（原子性验收 P5-6）。
                if (Directory.Exists(_target))
                    Directory.Delete(_target, recursive: true);
                if (hadOld && Directory.Exists(_backup))
                    Directory.Move(_backup, _target);
                throw;
            }
        }
        catch (Exception ex)
        {
            if (Directory.Exists(_staging))
                Directory.Delete(_staging, recursive: true);
            return Fail("app.update.coreApplyFailed", ex.Message);
        }
    }

    // 递归复制目录（staging 准备；与 L1 同构，独立实现保持封装）。
    private static void CopyDirectory(string source, string destination)
    {
        Directory.CreateDirectory(destination);
        foreach (var file in Directory.EnumerateFiles(source))
            File.Copy(file, Path.Combine(destination, Path.GetFileName(file)), overwrite: true);
        foreach (var dir in Directory.EnumerateDirectories(source))
            CopyDirectory(dir, Path.Combine(destination, Path.GetFileName(dir)));
    }

    private static OperationResult<string> Fail(string code, string message)
        => OperationResult<string>.Fail(new ErrorEnvelope
        {
            Code = new ErrorCode(code),
            Message = string.Format(CultureInfo.CurrentCulture, message),
        });
}