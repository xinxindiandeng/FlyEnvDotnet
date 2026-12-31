namespace FlyEnv.NonFunctional.Tests;

/// <summary>测试用临时工作区：创建/清理一次性目录（失败时也尽量清掉，不掩盖断言失败）。</summary>
internal static class TestWorkspace
{
    /// <summary>创建一个带随机后缀的临时目录。</summary>
    /// <param name="prefix">目录名前缀（纯 ASCII，便于排查）。</param>
    /// <returns>绝对路径。</returns>
    public static string CreateRoot(string prefix)
    {
        var root = Path.Combine(Path.GetTempPath(), "flyenv-nf-" + prefix + "-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        return root;
    }

    /// <summary>递归删除目录（忽略占用/权限导致的清理失败）。</summary>
    /// <param name="path">目录路径。</param>
    public static void TryDelete(string path)
    {
        try
        {
            if (Directory.Exists(path))
                Directory.Delete(path, recursive: true);
        }
        catch (IOException)
        {
            // 句柄晚释放：残留无害，不掩盖断言失败。
        }
        catch (UnauthorizedAccessException)
        {
            // 同上。
        }
    }
}
