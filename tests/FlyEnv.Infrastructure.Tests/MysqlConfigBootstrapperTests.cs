using FlyEnv.Infrastructure.Databases;

namespace FlyEnv.Infrastructure.Tests;

/// <summary>
/// my.ini 生成与初始化判据的回归锁（2026-12-03 对齐上游时连踩三坑）：
/// ① 配置里写绝对路径 → 中文路径按 ANSI 解坏；
/// ② 配置里写 init-file → --initialize 阶段读不到文件直接中止；
/// ③ mysqld 初始化失败仍返回退出码 0 → 只信退出码会把失败当成功。
/// 这些不是「风格问题」，每一条都在真实网盘上让 MySQL 起不来，因此逐条锁住。
/// </summary>
public class MysqlConfigBootstrapperTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "flyenv-mysql-test-" + Guid.NewGuid().ToString("N"));

    public MysqlConfigBootstrapperTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); }
        catch (IOException) { /* 测试清理失败不影响结论 */ }
        GC.SuppressFinalize(this);
    }

    [Fact(DisplayName = "my.ini 不含绝对路径、不含 init-file，只留相对 log-error")]
    public void ConfigFile_HasNoAbsolutePaths_AndNoInitFile()
    {
        var ini = MysqlConfigBootstrapper.EnsureConfigFile(_root, 3306);
        var text = File.ReadAllText(ini);

        text.Should().Contain("port=3306");
        text.Should().Contain("log-error=flyenv-error.log");
        // 绝对路径一旦写进 INI，非 ASCII 安装目录会被按 ANSI 解坏（basedir 变成盘符根）。
        text.Should().NotContain(_root, "配置里不应出现安装根路径");
        text.Should().NotContain(":\\", "配置里不应出现任何盘符绝对路径");
        // init-file 在 --initialize 阶段也会被读取，那时文件还不存在 → 初始化直接中止。
        text.Should().NotContain("init-file", "init-file 必须由启动参数提供，不能写在 my.ini");
    }

    [Fact(DisplayName = "my.ini 已存在时不覆盖（保留用户改动）")]
    public void ConfigFile_ExistingFile_IsNotOverwritten()
    {
        var ini = Path.Combine(_root, MysqlConfigBootstrapper.ConfigFileName);
        File.WriteAllText(ini, "[mysqld]\nport=4406\n");

        var returned = MysqlConfigBootstrapper.EnsureConfigFile(_root, 3306);

        returned.Should().Be(ini);
        File.ReadAllText(ini).Should().Contain("port=4406");
    }

    [Fact(DisplayName = "init-file 落在安装根且内容为幂等的 ALTER USER")]
    public void InitFile_IsWrittenAtInstallRoot()
    {
        var path = MysqlConfigBootstrapper.EnsureInitFile(_root);

        // 不能放 data/：--initialize 要求数据目录为空，先放文件会被拒。
        path.Should().Be(Path.Combine(_root, MysqlConfigBootstrapper.InitFileName));
        Directory.Exists(Path.Combine(_root, "data")).Should().BeFalse();
        File.ReadAllText(path).Should().Contain("ALTER USER 'root'@'localhost' IDENTIFIED BY 'root'");
    }

    [Fact(DisplayName = "初始化判据只看 data/mysql，不看退出码")]
    public void IsInitialized_RequiresSystemSchemaDirectory()
    {
        MysqlConfigBootstrapper.IsInitialized(_root).Should().BeFalse();

        // 只有 data/ 而没有 data/mysql/ = 典型的「初始化中途失败」残留。
        Directory.CreateDirectory(Path.Combine(_root, "data"));
        MysqlConfigBootstrapper.IsInitialized(_root).Should().BeFalse();
        MysqlConfigBootstrapper.NeedsInitialize(_root).Should().BeTrue();

        Directory.CreateDirectory(Path.Combine(_root, "data", "mysql"));
        MysqlConfigBootstrapper.IsInitialized(_root).Should().BeTrue();
        MysqlConfigBootstrapper.NeedsInitialize(_root).Should().BeFalse();
    }
}
