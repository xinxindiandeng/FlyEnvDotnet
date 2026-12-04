using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using FlyEnv.Core.PackageContracts;
using FlyEnv.Core.ValueObjects;

namespace FlyEnv.Infrastructure.Download;

/// <summary>差分更新结果（DiffUpdater 出参）。</summary>
public sealed record DiffUpdateResult
{
    /// <summary>是否走了差分路径（false 表示不可差分，调用方回退全量）。</summary>
    public bool IsDiff { get; init; }

    /// <summary>是否成功。</summary>
    public bool Succeeded { get; init; }

    /// <summary>实际下载字节数（仅差异文件；未变文件本地复用，零网络）。</summary>
    public long DownloadedBytes { get; init; }

    /// <summary>归并输出的新版本解压目录。</summary>
    public string ExtractDir { get; init; } = string.Empty;

    /// <summary>失败原因（Succeeded=false 时）。</summary>
    public string? Error { get; init; }
}

/// <summary>
/// 差分更新器（P7 验收 5 / 下载分流）。
/// 经 IDiffProvider 算出差异清单后：
/// 未变文件从旧版本目录本地复用（零网络），仅对新增/变更文件发起下载，
/// 归并到新版本目录，返回实际下载字节数以证明增量 &lt; 全量。
/// 应用前先校验目标清单签名（P7 验收 7），验签失败拒绝并清理输出目录。
/// 不可差分时返回 IsDiff=false，调用方回退全量安装。
/// 单文件 URL 约定为 baseDownloadUrl + "/" + 相对路径。
/// </summary>
public sealed class DiffUpdater
{
    private readonly IDiffProvider _diff;
    private readonly IDownloadService _download;
    private readonly IDownloadVerifier? _verifier;
    private readonly string? _manifestPublicKeyBase64;

    /// <summary>构造差分更新器。</summary>
    /// <param name="diff">差分提供者。</param>
    /// <param name="download">下载传输（I11，逐文件拉取）。</param>
    /// <param name="verifier">下载校验器（含清单签名校验，P7 验收 7）；null 则跳过清单验签。</param>
    /// <param name="manifestPublicKeyBase64">清单公钥（Base64 SPKI）；null/空则跳过验签。</param>
    public DiffUpdater(
        IDiffProvider diff,
        IDownloadService download,
        IDownloadVerifier? verifier = null,
        string? manifestPublicKeyBase64 = null)
    {
        _diff = diff;
        _download = download;
        _verifier = verifier;
        _manifestPublicKeyBase64 = manifestPublicKeyBase64;
    }

    /// <summary>
    /// 执行差分更新（仅下载差异文件，未变文件本地复用）。
    /// </summary>
    /// <param name="installedManifest">已安装版本清单（可为 null，表示无从差分）。</param>
    /// <param name="installedExtractDir">已安装版本解压目录（本地复用未变文件）。</param>
    /// <param name="targetManifest">目标版本清单。</param>
    /// <param name="baseDownloadUrl">目标版本文件基址（单文件 URL = baseUrl/相对路径）。</param>
    /// <param name="newExtractDir">新版本解压目录（归并输出）。</param>
    /// <param name="progress">下载进度推送（可为 null）。</param>
    /// <param name="ct">取消令牌。</param>
    /// <returns>差分更新结果。</returns>
    public async Task<DiffUpdateResult> ApplyAsync(
        PackageManifest? installedManifest,
        string installedExtractDir,
        PackageManifest targetManifest,
        string baseDownloadUrl,
        string newExtractDir,
        IProgress<DownloadProgress>? progress,
        CancellationToken ct)
    {
        var diff = _diff.ComputeDiff(installedManifest, targetManifest);
        if (!diff.IsApplicable)
            return new DiffUpdateResult { IsDiff = false, Succeeded = false };

        // 清单签名校验（P7 验收 7）：验签失败 → 拒绝，不下载任何文件。
        if (_verifier is not null
            && !_verifier.VerifyManifestSignature(targetManifest, _manifestPublicKeyBase64))
        {
            if (Directory.Exists(newExtractDir)) Directory.Delete(newExtractDir, recursive: true);
            return new DiffUpdateResult { IsDiff = true, Succeeded = false, Error = "manifest signature invalid" };
        }

        Directory.CreateDirectory(newExtractDir);
        long downloaded = 0;

        // 未变文件：从旧版本目录本地复用（零网络）。
        foreach (var file in targetManifest.Files)
        {
            if (!diff.HasChanges || !diff.ChangedPaths.Contains(file.RelativePath, StringComparer.OrdinalIgnoreCase))
            {
                var src = Path.Combine(installedExtractDir, file.RelativePath);
                if (File.Exists(src))
                    CopyFile(src, Path.Combine(newExtractDir, file.RelativePath));
            }
        }

        // 变更文件：仅下载差异项。
        foreach (var rel in diff.ChangedPaths)
        {
            var url = baseDownloadUrl.TrimEnd('/') + "/" + rel;
            var request = new DownloadRequest
            {
                Item = new OnlineVersionItem { Url = url, Version = targetManifest.Version, SourceId = "diff" },
                DestinationDir = newExtractDir,
                ExpectedSha256 = targetManifest.Files.FirstOrDefault(
                    f => string.Equals(f.RelativePath, rel, StringComparison.OrdinalIgnoreCase))?.Sha256,
            };
            var dl = await _download.DownloadAsync(request, progress, ct).ConfigureAwait(false);
            if (!dl.Succeeded)
                return new DiffUpdateResult { IsDiff = true, Succeeded = false, DownloadedBytes = downloaded, Error = dl.Error };

            downloaded += new FileInfo(dl.LocalPath).Length;
            // DownloadService 按 URL 末段落盘（文件名=相对路径末段），嵌套路径需移回原位。
            var targetFile = Path.Combine(newExtractDir, rel);
            if (!string.Equals(Path.GetFileName(dl.LocalPath), rel, StringComparison.OrdinalIgnoreCase))
            {
                Directory.CreateDirectory(Path.GetDirectoryName(targetFile)!);
                File.Move(dl.LocalPath, targetFile, overwrite: true);
            }
        }

        return new DiffUpdateResult { IsDiff = true, Succeeded = true, DownloadedBytes = downloaded, ExtractDir = newExtractDir };
    }

    private static void CopyFile(string src, string dst)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(dst)!);
        File.Copy(src, dst, overwrite: true);
    }
}