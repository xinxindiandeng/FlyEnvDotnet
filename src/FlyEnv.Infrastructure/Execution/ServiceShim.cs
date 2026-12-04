using System.IO;
using System.Runtime.InteropServices;

namespace FlyEnv.Infrastructure.Execution;

/// <summary>
/// 服务 shim 写入器（A4/I5，P4 结转）。
/// &lt;runpath&gt;/shims/&lt;flag&gt;(.cmd/.sh) 包装器指向当前启用版本的 bin 绝对路径；
/// 版本切换后覆写，实现 `php -v` 等 CLI 语义随 shim 生效。
/// 原子替换：先写 .tmp 再 File.Move(overwrite)（同卷原子，无半写中间态）。
/// ponytail: Unix 可执行位无法经 File API 设置，chmod +x 由打包/安装链路负责；
/// Helper 的 WriteShimPath 特权操作（写入系统 PATH）待 Elevation 链路接入时复用本渲染。
/// </summary>
public static class ServiceShim
{
    /// <summary>
    /// 写入（或版本切换后覆写）shim 文件。
    /// </summary>
    /// <param name="shimsDir">shim 目录（如 {runpath}/shims）。</param>
    /// <param name="flag">模块规范名（文件名）。</param>
    /// <param name="targetBin">目标 bin 绝对路径（当前启用版本）。</param>
    public static void Write(string shimsDir, string flag, string targetBin)
    {
        Directory.CreateDirectory(shimsDir);
        var path = PathOf(shimsDir, flag);
        var tmp = path + ".tmp";

        // 决策：win=cmd 包装器透传参数；unix=exec 替换进程（语义与直接调用一致）。
        var content = RuntimeInformation.IsOSPlatform(OSPlatform.Windows)
            ? $"@echo off\r\n\"{targetBin}\" %*\r\n"
            : $"#!/bin/sh\nexec \"{targetBin}\" \"$@\"\n";

        File.WriteAllText(tmp, content);
        File.Move(tmp, path, overwrite: true);
    }

    /// <summary>shim 文件路径（测试断言用，与 Write 同一命名规则）。</summary>
    public static string PathOf(string shimsDir, string flag)
        => Path.Combine(shimsDir, flag + (RuntimeInformation.IsOSPlatform(OSPlatform.Windows) ? ".cmd" : ".sh"));
}
