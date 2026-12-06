using FluentAssertions;
using FlyEnv.Application.Environment;
using FlyEnv.Core.ModuleContracts;

namespace FlyEnv.Application.Tests;

/// <summary>
/// 子进程环境渲染：PATH 前置 + 继承变量的清理。
/// </summary>
public sealed class EnvRendererTests
{
    [Fact(DisplayName = "CLASSPATH 必须屏蔽：宿主残值会让托管 JVM 服务在 JarHell 阶段崩溃")]
    public void Render_ShouldClearInheritedClasspath()
    {
        var env = EnvRenderer.Render(
            new EnvironmentContributionData { Flag = ModuleFlags.Elasticsearch },
            installRoot: @"C:\flyenv\elasticsearch\9.5.7");

        // 实证：本机 CLASSPATH 指向已不存在的 D:\Java\lib\dt.jar（JDK 9 起删除），
        // Elasticsearch 9.5.7 启动即 NoSuchFileException；清空后可正常起来。
        env.Should().ContainKey("CLASSPATH");
        env["CLASSPATH"].Should().BeEmpty("继承的 CLASSPATH 属于宿主机残留，不能流入托管服务");
    }

    [Fact(DisplayName = "模块 PATH 段仍按优先级前置（清理 CLASSPATH 不影响 PATH 语义）")]
    public void Render_ShouldPrefixModulePathSegments()
    {
        var root = Path.Combine(Path.GetTempPath(), "flyenv-env-" + Guid.NewGuid().ToString("N"));

        var env = EnvRenderer.Render(
            new EnvironmentContributionData
            {
                Flag = ModuleFlags.Php,
                PathSegments = [new PathSegment { BinRelPath = "bin", Priority = 10 }],
            },
            root);

        env[EnvRenderer.PathKey].Should().StartWith(Path.Combine(root, "bin"));
    }
}
