using System.Text.Json;
using System.Text.RegularExpressions;

namespace FlyEnv.E2ETests;

/// <summary>
/// 覆盖审计：把「每个分类都有真链路」这件事变成可执行的断言，而不是一句文档结论。
/// </summary>
/// <remarks>
/// 为什么需要它：真链路最危险的退化不是「红了」，而是**悄悄少了一条**——
/// 删掉一个场景文件，<c>dotnet test</c> 依然全绿，只是少覆盖了一个分类，没有任何信号。
/// 这条审计从两侧取证并交叉校验：
/// 一侧读模块档案（<c>src/FlyEnv.Modules/*/PlatformProfile.json</c>）得到**产品实际有哪些分类**，
/// 另一侧读本工程的源码得到**实际写了哪些场景**，两边对不上就红。
/// <para>
/// 它是普通 <see cref="Fact"/> 而不是 <see cref="E2eFactAttribute"/>：不下载、不起服务、
/// 毫秒级完成，所以在 <c>ci.yml</c> 的每次 PR 上都会跑——覆盖退化在合并前就该被挡住，
/// 而不是等到每周一次的 e2e 才发现。
/// </para>
/// <para>
/// 判据里特意区分了三种覆盖：<b>真实全链路</b>（装→起→从外部观测业务效果）、
/// <b>诚实判据</b>（上游没有 Windows 构建时，断言产品如实报告"装不了"而不是假装成功）、
/// <b>平台受限</b>（有构建，但在当前 CI 账户下跑不起来，例如 PG 拒绝管理员身份）。
/// 后两种不是"降级通过"——它们验的是另外两件事，而且前提一变就会自己红，提醒换成真链路。
/// </para>
/// </remarks>
public sealed class CoverageAuditTests
{
    /// <summary>覆盖方式。</summary>
    private enum Coverage
    {
        /// <summary>装真包、起真进程、从外部观测业务效果。</summary>
        RealScene,

        /// <summary>上游无 Windows 构建：断言产品如实失败，而不是假装成功。</summary>
        HonestCriterion,

        /// <summary>有 Windows 构建，但在当前 CI 账户下无法运行（PG 拒绝管理员身份）。</summary>
        PlatformLimited,

        /// <summary>
        /// 上游有构建，但**包格式**装不出运行时（python 只发 <c>.exe</c> 安装器）。
        /// 判据：装完之后声明入口不存在，且启动如实失败——不是「没有包」，也不是「跑不起来」。
        /// </summary>
        PackageNotRuntime,
    }

    /// <summary>一条覆盖声明：哪个模块代表哪个分类、用哪种方式、为什么。</summary>
    /// <param name="Module">代表模块。</param>
    /// <param name="Category">模块分类（必须与档案一致，见 <see cref="DeclaredCategory_MatchesModuleProfile"/>）。</param>
    /// <param name="Kind">覆盖方式。</param>
    /// <param name="Why">选它做代表 / 为什么只能是诚实判据。</param>
    private sealed record Scene(string Module, string Category, Coverage Kind, string Why);

    /// <summary>分类 → 代表场景。这张表就是审计的"应然"。</summary>
    private static readonly Scene[] Expected =
    [
        new("ollama", "Ai", Coverage.RealScene, "AI 类别里唯一装完即常驻、有对外 API 的模块"),
        new("nginx", "WebServer", Coverage.RealScene, "读 conf 里的 root 的经典模型；caddy 另有一条走 Caddyfile 的链路"),
        new("node", "Language", Coverage.RealScene, "工具型运行时：判据是「能执行代码」而不是「进程在」；php 另有一条走 fastcgi 的链路"),
        new("java", "Language", Coverage.RealScene, "JDK：单文件源码启动（编译+运行）+ com.sun.net.httpserver 起真实服务"),
        new("golang", "Language", Coverage.RealScene, "工具链：go run 编译执行 + net/http 起真实服务"),
        new("mysql", "DataBaseServer", Coverage.RealScene, "关系型 CRUD + 重启持久化；qdrant 另有一条向量检索链路"),
        new("redis", "CacheAndQueue", Coverage.RealScene, "协议应答 + 服务端状态累积 + 落盘后重启仍在"),
        new("consul", "ServiceGovernance", Coverage.RealScene, "选主状态 + KV 写入读回（base64 逐字相等）"),
        new("mailpit", "EmailServer", Coverage.RealScene, "SMTP 投递 + 管理 API 查得到 + 正文可取回"),
        new("meilisearch", "SearchEngine", Coverage.RealScene, "建索引 → 写入 → 命中 → 生词 0 命中"),
        new("minio", "ObjectStorage", Coverage.RealScene, "签名后建桶/写对象/读回同一份字节/删除后 404 + 重启仍在"),
        new("tomcat", "Other", Coverage.RealScene, "批处理入口 + webapps 部署生效 + 错误页来自 Tomcat 本身"),
        new("frps", "NetworkTunnel", Coverage.HonestCriterion, "源里没有 Windows 构建（frps/frpc/cloudflared 均 0 个版本）"),
        new("pureftpd", "FtpServer", Coverage.HonestCriterion, "源里没有 Windows 构建（pureftpd/ftpsrv 均 0 个版本）"),
        new("adguardhome", "DnsServer", Coverage.HonestCriterion, "源里没有 Windows 构建；numa 有构建但档案声明 skipSmokeStart，无法无人值守启动"),
        new("docker", "ContainerRuntime", Coverage.HonestCriterion, "源里没有 Windows 构建（docker/podman 均 0 个版本）"),
        new("python", "Language", Coverage.PackageNotRuntime,
            "有 116 个 Windows 版本，但全是 .exe 安装器；解压层只按魔数原样落盘，装不出运行时"),
        new("dotnet", "Language", Coverage.HonestCriterion, "OneEnv 源没有 Windows 包；原版是从微软 releases-index.json 抓的"),
        new("postgresql", "DataBaseServer", Coverage.PlatformLimited,
            "有 Windows 构建，但 PG 拒绝以管理员身份运行，而 CI runner 就是管理员"),
    ];

    /// <summary>纯 CLI 工具型分类：没有常驻进程，「服务是否正常」不适用。</summary>
    private static readonly string[] NonServiceCategories = ["Console", "AiCoding"];

    // AssertNoBuildAsync("scene", ["a", "b"]) 的模块列表 —— 诚实判据的声明点。
    private static readonly Regex HonestCall = new(
        "AssertNoBuildAsync\\(\\s*\"[a-z\\-]+\"\\s*,\\s*\\[(?<list>[^\\]]*)\\]",
        RegexOptions.CultureInvariant);

    private static readonly Regex QuotedName = new(
        "\"(?<name>[a-z0-9\\-]+)\"",
        RegexOptions.CultureInvariant);

    /// <summary>产品里每个有常驻服务的分类，都必须在这张覆盖表里出现。</summary>
    /// <remarks>
    /// 反证方式：把 <see cref="Expected"/> 里任意一行删掉，这条立刻红并点名缺哪个分类。
    /// 这就是它存在的意义——新增一个分类的模块而没配 E2E 时，合并前就会被挡住。
    /// </remarks>
    [Fact]
    public void EveryServiceCategory_HasEndToEndCoverage()
    {
        var fromProfiles = ModuleCategories().Values
            .Where(category => !NonServiceCategories.Contains(category, StringComparer.Ordinal))
            .Distinct(StringComparer.Ordinal)
            .ToHashSet(StringComparer.Ordinal);

        var covered = Expected.Select(scene => scene.Category).ToHashSet(StringComparer.Ordinal);

        fromProfiles.Should().BeSubsetOf(
            covered,
            "产品里每个有常驻服务的分类都必须有真链路（或明确的诚实判据）覆盖；" +
            "缺的那个分类就是审计漏掉的口子。档案里读到的分类：" +
            string.Join(", ", fromProfiles.Order(StringComparer.Ordinal)));
    }

    /// <summary>覆盖表里声明的模块，必须在测试源码里真的出现（且方式对得上）。</summary>
    /// <remarks>
    /// 只查表不查源码的话，这份表就是一张空头支票：删了场景文件表还留着，审计照样绿。
    /// 所以这里同时校验两件事——模块名在源码里被引用过，以及「真实场景」没有被偷偷降级成
    /// 「诚实判据」（把 minio 挪进 AssertNoBuildAsync 的列表会立刻红）。
    /// </remarks>
    [Fact]
    public void DeclaredScenes_ExistInTestSources()
    {
        var sources = TestSources();
        var honestModules = HonestModules(sources);

        foreach (var scene in Expected)
        {
            sources.Should().Contain(
                "\"" + scene.Module + "\"",
                $"覆盖表声明了 {scene.Category} 由 {scene.Module} 代表，但测试源码里找不到这个模块名——" +
                "要么场景被删了，要么这张表已经过期");

            switch (scene.Kind)
            {
                case Coverage.RealScene:
                    honestModules.Should().NotContain(
                        scene.Module,
                        $"{scene.Module} 被声明为真实全链路，就不能同时出现在「无 Windows 构建」的诚实判据里");
                    break;

                case Coverage.HonestCriterion:
                    honestModules.Should().Contain(
                        scene.Module,
                        $"{scene.Module} 被声明为诚实判据，就必须真的出现在 AssertNoBuildAsync 的模块列表里——" +
                        "否则「上游确实没有构建」这件事没有任何用例在验证");
                    break;

                case Coverage.PackageNotRuntime:
                    // 与 HonestCriterion 的差别正是它存在的理由：有构建就不能进「无构建」的列表，
                    // 否则上游补包时没有任何信号。实测代价：python 曾因上游有 116 个包而在这条上红过。
                    honestModules.Should().NotContain(
                        scene.Module,
                        $"{scene.Module} 上游**有** Windows 构建（只是格式装不出运行时），" +
                        "把它塞进「无构建」的诚实判据里，测的是另一个前提，得到的绿是假的");
                    break;

                default:
                    // PlatformLimited（有构建但当前账户下跑不了）不属于「无构建」，
                    // 它的判据写在 PostgresE2eTests 里，不该混进 AssertNoBuildAsync。
                    honestModules.Should().NotContain(
                        scene.Module,
                        $"{scene.Module} 有 Windows 构建，不能声明成「无构建」——那会让上游补包时没有信号");
                    break;
            }
        }
    }

    /// <summary>覆盖表写的分类必须与模块档案一致。</summary>
    /// <remarks>
    /// 分类写错不会让任何用例变红，只会让审计报告说谎——而审计的价值全在"它说的是真的"。
    /// </remarks>
    [Fact]
    public void DeclaredCategory_MatchesModuleProfile()
    {
        var categories = ModuleCategories();

        foreach (var scene in Expected)
        {
            categories.Should().ContainKey(
                scene.Module, $"{scene.Module} 必须有模块档案，否则覆盖表引用了一个不存在的模块");
            categories[scene.Module].Should().Be(
                scene.Category,
                $"{scene.Module} 在档案里是 {categories[scene.Module]}，覆盖表却写成 {scene.Category}");
        }
    }

    /// <summary>读模块档案：模块名 → 分类。</summary>
    /// <returns>字典（键为模块 app 名）。</returns>
    private static Dictionary<string, string> ModuleCategories()
    {
        var modulesRoot = Path.Combine(RepoRoot(), "src", "FlyEnv.Modules");
        var result = new Dictionary<string, string>(StringComparer.Ordinal);

        foreach (var file in Directory.EnumerateFiles(modulesRoot, "PlatformProfile.json", SearchOption.AllDirectories))
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(file));
            if (!doc.RootElement.TryGetProperty("module", out var module))
                continue;
            if (!module.TryGetProperty("app", out var app) || !module.TryGetProperty("category", out var category))
                continue;

            var name = app.GetString();
            var value = category.GetString();
            if (!string.IsNullOrEmpty(name) && !string.IsNullOrEmpty(value))
                result[name] = value;
        }

        result.Should().NotBeEmpty("一个模块档案都没读到，说明仓库根找错了；此时这条审计没有意义，必须红");
        return result;
    }

    /// <summary>把本工程的全部测试源码拼成一份文本（只扫项目目录，不含 bin/obj）。</summary>
    /// <returns>源码全文。</returns>
    private static string TestSources()
        => string.Concat(
            Directory.EnumerateFiles(Path.Combine(RepoRoot(), "tests", "FlyEnv.E2E.Tests"), "*.cs")
                .Select(File.ReadAllText));

    /// <summary>从 <c>AssertNoBuildAsync</c> 的调用里取出被声明为「无 Windows 构建」的模块名。</summary>
    /// <param name="sources">源码全文。</param>
    /// <returns>模块名集合。</returns>
    private static HashSet<string> HonestModules(string sources)
    {
        var result = new HashSet<string>(StringComparer.Ordinal);
        foreach (var call in HonestCall.Matches(sources).Cast<Match>())
        {
            foreach (var quoted in QuotedName.Matches(call.Groups["list"].Value).Cast<Match>())
                result.Add(quoted.Groups["name"].Value);
        }
        return result;
    }

    /// <summary>从测试程序集所在目录向上找仓库根（以 <c>FlyEnv.slnx</c> 为标记）。</summary>
    /// <returns>仓库根绝对路径。</returns>
    /// <remarks>
    /// 不用相对路径：`dotnet test` 的工作目录由调用方决定，而 <see cref="AppContext.BaseDirectory"/>
    /// 永远是测试程序集所在的 bin 目录，从它向上走是唯一稳定的定位方式。
    /// </remarks>
    private static string RepoRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "FlyEnv.slnx")))
            directory = directory.Parent;

        if (directory is null)
            throw new InvalidOperationException(
                $"从 {AppContext.BaseDirectory} 向上找不到 FlyEnv.slnx，无法定位仓库根——覆盖审计无法执行");

        return directory.FullName;
    }
}
