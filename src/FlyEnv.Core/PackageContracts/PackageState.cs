namespace FlyEnv.Core.PackageContracts;

/// <summary>
/// 包状态机（开发文档 A16 / P1 验收清单 状态机）。
/// 流程：Downloading → Downloaded(已校验) → Installed(bin 定位成功)；
/// 任一步失败 → Failed（并清理临时文件）。
/// </summary>
public enum PackageState
{
    /// <summary>下载中（流式写入 paths.downloads）。</summary>
    Downloading,

    /// <summary>已下载且 SHA256 校验通过，待解压登记。</summary>
    Downloaded,

    /// <summary>已解压且 bin 定位成功，可进入使用阶段（P3）。</summary>
    Installed,

    /// <summary>任一阶段失败（下载/校验/解压），临时文件已清理。</summary>
    Failed,
}
