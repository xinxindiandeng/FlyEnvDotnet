using System.Globalization;
using FlyEnv.Application.Sites;
using FlyEnv.Core.Errors;
using FlyEnv.Core.Sites;
using FlyEnv.Ui.ViewModels;

namespace FlyEnv.Ui.Tests;

/// <summary>
/// 站点页 VM 的「编辑」路径（P8 界面 02 ext:site）。
/// 重点不在"能改" —— 而在**只改表单上有的字段**：
/// 表单没有别名/反代/重写输入框，若保存时拼一份全新的 SiteSpec，这些字段会被静默清空。
/// </summary>
public sealed class SiteManagementViewModelTests
{
    [Fact(DisplayName = "默认新建模式：主按钮是「创建站点」，IsEditing=false")]
    public void Constructor_StartsInCreateMode()
    {
        var sites = new StubSites();

        var vm = new SiteManagementViewModel(sites);

        vm.IsEditing.Should().BeFalse();
        vm.PrimaryButtonText.Should().Be(UiStrings.SiteBtnCreate);
    }

    [Fact(DisplayName = "点编辑 → 四个字段灌进表单 + 主按钮变「保存修改」")]
    public void Edit_LoadsFieldsFromStoredSpec()
    {
        var sites = new StubSites();
        sites.Seed(new SiteSpec
        {
            Name = "demo.test", Root = "/srv/demo", Type = "php", Port = 8080, PhpVersion = "8.3",
            Ssl = new SiteSsl { UseSsl = true, AutoSsl = true },
        });
        var vm = new SiteManagementViewModel(sites);

        vm.EditCommand.Execute(vm.Sites[0]);

        vm.Name.Should().Be("demo.test");
        vm.Root.Should().Be("/srv/demo");
        vm.SiteType.Should().Be("php");
        vm.Port.Should().Be(8080);
        vm.UseSsl.Should().BeTrue();
        vm.IsEditing.Should().BeTrue();
        vm.PrimaryButtonText.Should().Be(UiStrings.SiteBtnSave);
        vm.StatusText.Should().Be(string.Format(CultureInfo.CurrentCulture, UiStrings.SiteEditing, "demo.test"));
    }

    [Fact(DisplayName = "编辑保存：只改表单四字段，PHP 版本等原样保留")]
    public async Task Save_InEditMode_KeepsFieldsNotOnTheForm()
    {
        var sites = new StubSites();
        sites.Seed(new SiteSpec
        {
            Name = "demo.test", Root = "/srv/demo", Type = "php", Port = 80,
            PhpVersion = "8.3", Alias = ["alias.test"],
        });
        var vm = new SiteManagementViewModel(sites);
        vm.EditCommand.Execute(vm.Sites[0]);

        vm.Port = 8088;
        await vm.SaveCommand.ExecuteAsync(null);

        sites.Updated.Should().HaveCount(1);
        var (original, updated) = sites.Updated[0];
        original.Should().Be("demo.test");
        updated.Port.Should().Be(8088);
        updated.PhpVersion.Should().Be("8.3", "表单已加载 8.3，未改版本时保存不该把它清掉");
        updated.Alias.Should().BeEquivalentTo(["alias.test"]);
        sites.Created.Should().BeEmpty("编辑模式不能走新建");
        vm.StatusText.Should().Be(string.Format(CultureInfo.CurrentCulture, UiStrings.SiteUpdated, "demo.test"));
    }

    [Fact(DisplayName = "编辑时改域名：保存后编辑锚点跟着新名走（下一次保存仍能找到）")]
    public async Task Save_Rename_MovesEditingAnchor()
    {
        var sites = new StubSites();
        sites.Seed(new SiteSpec { Name = "old.test", Root = "/srv/demo", Port = 80 });
        var vm = new SiteManagementViewModel(sites);
        vm.EditCommand.Execute(vm.Sites[0]);

        vm.Name = "new.test";
        await vm.SaveCommand.ExecuteAsync(null);
        vm.Port = 8081;
        await vm.SaveCommand.ExecuteAsync(null); // 不挪锚点的话这里会拿 old.test 去找站点

        sites.Updated.Should().HaveCount(2);
        sites.Updated[1].Original.Should().Be("new.test");
        vm.EditingName.Should().Be("new.test");
        vm.Sites.Select(r => r.Name).Should().Contain("new.test");
    }

    [Fact(DisplayName = "新建模式下保存 → 走 CreateSiteAsync（带上表单字段）")]
    public async Task Save_InCreateMode_CreatesSite()
    {
        var sites = new StubSites();
        var vm = new SiteManagementViewModel(sites)
        {
            Name = " fresh.test ",
            Root = " /srv/fresh ",
            SiteType = "node",
            Port = 3000,
        };

        await vm.SaveCommand.ExecuteAsync(null);

        sites.Created.Should().HaveCount(1);
        var created = sites.Created[0];
        created.Name.Should().Be("fresh.test", "首尾空格要裁掉，否则会拼进 hosts 行与 conf 文件名");
        created.Root.Should().Be("/srv/fresh");
        created.Type.Should().Be("node");
        created.Port.Should().Be(3000);
        vm.IsEditing.Should().BeFalse();
    }

    [Fact(DisplayName = "端口非法（<=0 / 空）→ 回落 80，不把 0 写进 conf")]
    public async Task Save_PortZero_FallsBackTo80()
    {
        var sites = new StubSites();
        var vm = new SiteManagementViewModel(sites) { Name = "a.test", Root = "/srv/a", Port = 0 };

        await vm.SaveCommand.ExecuteAsync(null);

        sites.Created[0].Port.Should().Be(80);
    }

    [Fact(DisplayName = "HTTPS 开关：新建带自签 SSL，编辑取消勾选清掉证书路径")]
    public async Task Save_TogglesSsl()
    {
        var sites = new StubSites();
        var vm = new SiteManagementViewModel(sites)
        {
            Name = "ssl.test", Root = "/srv/ssl", UseSsl = true,
        };

        await vm.SaveCommand.ExecuteAsync(null);

        sites.Created[0].Ssl.UseSsl.Should().BeTrue();
        sites.Created[0].Ssl.AutoSsl.Should().BeTrue("勾选后由协调器自动签发证书");

        sites.Seed(new SiteSpec
        {
            Name = "old.test", Root = "/srv/demo",
            Ssl = new SiteSsl { UseSsl = true, AutoSsl = true, Cert = "/c.pem", Key = "/k.pem" },
        });
        var vm2 = new SiteManagementViewModel(sites);
        vm2.EditCommand.Execute(vm2.Sites.Single(r => r.Name == "old.test"));
        vm2.UseSsl = false;

        await vm2.SaveCommand.ExecuteAsync(null);

        var updated = sites.Updated.Single(u => u.Original == "old.test").Updated;
        updated.Ssl.UseSsl.Should().BeFalse();
        updated.Ssl.Cert.Should().BeEmpty("关掉 HTTPS 就不能再指向旧证书");
    }

    [Fact(DisplayName = "取消编辑 → 退出编辑模式，主按钮回到「创建站点」")]
    public void CancelEdit_LeavesEditMode()
    {
        var sites = new StubSites();
        sites.Seed(new SiteSpec { Name = "demo.test", Root = "/srv/demo", Port = 80 });
        var vm = new SiteManagementViewModel(sites);
        vm.EditCommand.Execute(vm.Sites[0]);

        vm.CancelEditCommand.Execute(null);

        vm.IsEditing.Should().BeFalse();
        vm.PrimaryButtonText.Should().Be(UiStrings.SiteBtnCreate);
    }

    [Fact(DisplayName = "编辑一个已被删掉的站点 → 给出「站点不存在」而不是空表单")]
    public void Edit_MissingSite_ReportsNotFoundAndRefreshes()
    {
        var sites = new StubSites();
        sites.Seed(new SiteSpec { Name = "demo.test", Root = "/srv/demo", Port = 80 });
        var vm = new SiteManagementViewModel(sites);
        var row = vm.Sites[0];
        sites.Remove("demo.test"); // 行还在 VM 里，但底层已经没了（别处删掉/手工改了 sites.json）

        vm.EditCommand.Execute(row);

        vm.IsEditing.Should().BeFalse();
        vm.StatusText.Should().Be(string.Format(CultureInfo.CurrentCulture, UiStrings.SiteNotFound, "demo.test"));
        vm.Sites.Should().BeEmpty();
    }

    [Fact(DisplayName = "删掉正在编辑的站点 → 自动退出编辑模式")]
    public async Task Delete_EditingSite_LeavesEditMode()
    {
        var sites = new StubSites();
        sites.Seed(new SiteSpec { Name = "demo.test", Root = "/srv/demo", Port = 80 });
        var vm = new SiteManagementViewModel(sites);
        vm.EditCommand.Execute(vm.Sites[0]);

        await vm.DeleteCommand.ExecuteAsync("demo.test");

        sites.Deleted.Should().ContainSingle().Which.Should().Be("demo.test");
        vm.IsEditing.Should().BeFalse("表单不能停在「正在编辑一个不存在的站点」上");
    }

    [Fact(DisplayName = "站点配置：读取 conf → 编辑保存交给协调器")]
    public async Task Config_LoadAndSave()
    {
        var sites = new StubSites { VhostConfig = "server { listen 80; }" };
        sites.Seed(new SiteSpec { Name = "demo.test", Root = "/srv/demo", Port = 80 });
        var vm = new SiteManagementViewModel(sites);

        vm.ShowConfigCommand.Execute(vm.Sites[0]);
        vm.IsShowingConfig.Should().BeTrue();
        vm.ConfigText.Should().Contain("listen 80");

        vm.ConfigText = "server { listen 8080; }";
        await vm.SaveConfigCommand.ExecuteAsync(null);

        sites.SavedConfigs.Should().ContainSingle().Which.Name.Should().Be("demo.test");
        vm.StatusText.Should().Be(string.Format(CultureInfo.CurrentCulture, UiStrings.SiteUpdated, "demo.test"));
    }

    [Theory(DisplayName = "域名/根目录为空或全空格 → 判无效，不调创建")]
    [InlineData("", "/srv/a")]
    [InlineData("   ", "/srv/a")]
    [InlineData("a.test", "")]
    [InlineData("a.test", "  ")]
    public async Task Save_MissingNameOrRoot_ReportsInvalidWithoutCreating(string name, string root)
    {
        var sites = new StubSites();
        var vm = new SiteManagementViewModel(sites) { Name = name, Root = root };

        await vm.SaveCommand.ExecuteAsync(null);

        vm.StatusText.Should().Be(UiStrings.SiteInvalid);
        sites.Created.Should().BeEmpty("校验都过不了就不该惊动协调器");
        vm.Sites.Should().BeEmpty();
    }

    [Theory(DisplayName = "删除空白名称 → 静默忽略，不调协调器")]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public async Task Delete_BlankName_IsIgnored(string? name)
    {
        var sites = new StubSites();
        var vm = new SiteManagementViewModel(sites);

        await vm.DeleteCommand.ExecuteAsync(name);

        sites.Deleted.Should().BeEmpty();
        vm.StatusText.Should().BeEmpty();
    }

    [Fact(DisplayName = "打开没有生成 conf 的站点 → 报失败且不打开编辑器")]
    public void ShowConfig_MissingVhost_ReportsFailureAndStaysClosed()
    {
        var sites = new StubSites(); // VhostConfig 默认 null：站点没跑过 apply 或 conf 被删
        sites.Seed(new SiteSpec { Name = "demo.test", Root = "/srv/demo", Port = 80 });
        var vm = new SiteManagementViewModel(sites);

        vm.ShowConfigCommand.Execute(vm.Sites[0]);

        vm.IsShowingConfig.Should().BeFalse();
        vm.ConfigText.Should().BeNull();
        vm.StatusText.Should().Be(string.Format(CultureInfo.CurrentCulture, UiStrings.StatusOpenFailed, "demo.test"));
    }

    [Fact(DisplayName = "未打开编辑器或文本为空时保存 → 静默跳过，不写 conf")]
    public async Task SaveConfig_NoOpenEditorOrNullText_DoesNothing()
    {
        var sites = new StubSites { VhostConfig = "server { listen 80; }" };
        var vm = new SiteManagementViewModel(sites);

        // 场景 1：编辑器根本没打开。
        await vm.SaveConfigCommand.ExecuteAsync(null);

        // 场景 2：编辑器开着但文本被清空（例如绑定还没回写）。
        vm.ConfigSiteName = "demo.test";
        vm.ConfigText = null;
        await vm.SaveConfigCommand.ExecuteAsync(null);

        sites.SavedConfigs.Should().BeEmpty();
    }

    [Fact(DisplayName = "配置保存失败 → 编辑器保留用户文本，方便改完重试")]
    public async Task SaveConfig_Failure_KeepsEditorOpenForRetry()
    {
        var sites = new StubSites
        {
            VhostConfig = "server { listen 80; }",
            SaveConfigResult = Fail("site.config.invalid"),
        };
        sites.Seed(new SiteSpec { Name = "demo.test", Root = "/srv/demo", Port = 80 });
        var vm = new SiteManagementViewModel(sites);
        vm.ShowConfigCommand.Execute(vm.Sites[0]);

        vm.ConfigText = "server { listen 99999; }";
        await vm.SaveConfigCommand.ExecuteAsync(null);

        vm.IsShowingConfig.Should().BeTrue("nginx -t 失败回滚后，用户还在编辑现场");
        vm.ConfigText.Should().Be("server { listen 99999; }", "失败不能把用户刚写的文本清掉");
        vm.StatusText.Should().Be(UiStrings.SiteUpdateFailed);
    }

    [Fact(DisplayName = "新建被协调器拒绝 → 报错且列表不出现幽灵行")]
    public async Task Create_Failure_ReportsAndKeepsListClean()
    {
        var sites = new StubSites { CreateResult = Fail("site.create.duplicate") };
        var vm = new SiteManagementViewModel(sites) { Name = "dup.test", Root = "/srv/dup" };

        await vm.SaveCommand.ExecuteAsync(null);

        vm.StatusText.Should().Be(UiStrings.SiteCreateFailed);
        vm.Sites.Should().BeEmpty();
        sites.Created.Should().ContainSingle("确实尝试过创建，但底层拒绝了");
    }

    [Fact(DisplayName = "编辑保存失败 → 保持编辑态与原名锚点，可修正后重试")]
    public async Task Update_Failure_KeepsEditingAnchorAndOriginalSite()
    {
        var sites = new StubSites { UpdateResult = Fail("site.update.invalid") };
        sites.Seed(new SiteSpec { Name = "demo.test", Root = "/srv/demo", Port = 80 });
        var vm = new SiteManagementViewModel(sites);
        vm.EditCommand.Execute(vm.Sites[0]);
        vm.Name = "new.test"; // 连改名一起失败：锚点不能跟着新名跑，否则重试找不到原站点
        vm.Port = 8088;

        await vm.SaveCommand.ExecuteAsync(null);

        vm.IsEditing.Should().BeTrue();
        vm.EditingName.Should().Be("demo.test");
        vm.StatusText.Should().Be(UiStrings.SiteUpdateFailed);
        sites.FindSite("demo.test").Should().NotBeNull("失败不该把原站点改掉");
    }

    [Fact(DisplayName = "删除失败 → 编辑态与配置编辑器都不关闭")]
    public async Task Delete_Failure_KeepsEditingAndConfig()
    {
        var sites = new StubSites
        {
            VhostConfig = "server { listen 80; }",
            DeleteResult = Fail("site.delete.busy"),
        };
        sites.Seed(new SiteSpec { Name = "demo.test", Root = "/srv/demo", Port = 80 });
        var vm = new SiteManagementViewModel(sites);
        vm.EditCommand.Execute(vm.Sites[0]);
        vm.ShowConfigCommand.Execute(vm.Sites[0]);

        await vm.DeleteCommand.ExecuteAsync("demo.test");

        vm.IsEditing.Should().BeTrue();
        vm.IsShowingConfig.Should().BeTrue();
        vm.StatusText.Should().Be(UiStrings.SiteDeleteFailed);
        vm.Sites.Should().ContainSingle("删除失败，行必须留在列表里");
    }

    [Fact(DisplayName = "删除别的站点 → 当前编辑/配置的那条不受影响")]
    public async Task Delete_OtherSite_KeepsCurrentEditingAndConfig()
    {
        var sites = new StubSites { VhostConfig = "server { listen 80; }" };
        sites.Seed(new SiteSpec { Name = "keep.test", Root = "/srv/keep", Port = 80 });
        sites.Seed(new SiteSpec { Name = "drop.test", Root = "/srv/drop", Port = 81 });
        var vm = new SiteManagementViewModel(sites);
        vm.EditCommand.Execute(vm.Sites.Single(r => r.Name == "keep.test"));
        vm.ShowConfigCommand.Execute(vm.Sites.Single(r => r.Name == "keep.test"));

        await vm.DeleteCommand.ExecuteAsync("drop.test");

        vm.IsEditing.Should().BeTrue();
        vm.ConfigSiteName.Should().Be("keep.test");
        vm.Sites.Select(r => r.Name).Should().BeEquivalentTo(["keep.test"]);
        vm.StatusText.Should().Be(string.Format(CultureInfo.CurrentCulture, UiStrings.SiteDeleted, "drop.test"));
    }

    [Fact(DisplayName = "删掉正在看配置的站点 → 配置编辑器一并关闭")]
    public async Task Delete_ConfigSite_ClosesEditor()
    {
        var sites = new StubSites { VhostConfig = "server { listen 80; }" };
        sites.Seed(new SiteSpec { Name = "demo.test", Root = "/srv/demo", Port = 80 });
        var vm = new SiteManagementViewModel(sites);
        vm.ShowConfigCommand.Execute(vm.Sites[0]);

        await vm.DeleteCommand.ExecuteAsync("demo.test");

        vm.IsShowingConfig.Should().BeFalse();
        vm.ConfigText.Should().BeNull();
        vm.StatusText.Should().Be(string.Format(CultureInfo.CurrentCulture, UiStrings.SiteDeleted, "demo.test"));
    }

    [Fact(DisplayName = "删除时域名大小写不同仍视为同一条 → 退出编辑")]
    public async Task Delete_EditingSite_IsCaseInsensitive()
    {
        var sites = new StubSites();
        sites.Seed(new SiteSpec { Name = "demo.test", Root = "/srv/demo", Port = 80 });
        var vm = new SiteManagementViewModel(sites);
        vm.EditCommand.Execute(vm.Sites[0]);

        await vm.DeleteCommand.ExecuteAsync("DEMO.TEST");

        vm.IsEditing.Should().BeFalse("大小写不同也是同一条站点，表单不能停在已删除的站点上");
    }

    [Fact(DisplayName = "新建：类型空白回落 static、端口非正回落 80、PHP 版本去空格")]
    public async Task Create_NormalizesBlankTypeNonPositivePortAndPhpVersion()
    {
        var sites = new StubSites();
        var vm = new SiteManagementViewModel(sites)
        {
            Name = "edge.test", Root = "/srv/edge", SiteType = "   ", Port = -1, PhpVersion = " 8.3.37 ",
        };

        await vm.SaveCommand.ExecuteAsync(null);

        var created = sites.Created.Single();
        created.Type.Should().Be("static");
        created.Port.Should().Be(80);
        created.PhpVersion.Should().Be("8.3.37");
    }

    [Fact(DisplayName = "编辑历史站点：类型字段为空时表单回落 static")]
    public void Edit_BlankType_FallsBackToStatic()
    {
        var sites = new StubSites();
        sites.Seed(new SiteSpec { Name = "old.test", Root = "/srv/old", Port = 80, Type = "" });
        var vm = new SiteManagementViewModel(sites);

        vm.EditCommand.Execute(vm.Sites[0]);

        vm.SiteType.Should().Be("static");
        vm.IsEditing.Should().BeTrue();
    }

    [Fact(DisplayName = "取消编辑保留表单内容（方便另存为新建）")]
    public void CancelEdit_KeepsFormValues()
    {
        var sites = new StubSites();
        sites.Seed(new SiteSpec { Name = "demo.test", Root = "/srv/demo", Port = 80 });
        var vm = new SiteManagementViewModel(sites);
        vm.EditCommand.Execute(vm.Sites[0]);

        vm.CancelEditCommand.Execute(null);

        vm.Name.Should().Be("demo.test");
        vm.Root.Should().Be("/srv/demo");
        vm.StatusText.Should().BeEmpty();
        vm.IsEditing.Should().BeFalse();
    }

    [Fact(DisplayName = "「跳过 hosts」勾选透传到协调器（新建与编辑）")]
    public async Task Save_PassesSkipHostsFlag()
    {
        var sites = new StubSites();
        var vm = new SiteManagementViewModel(sites) { Name = "a.test", Root = "/srv/a", SkipHosts = true };

        await vm.SaveCommand.ExecuteAsync(null);
        sites.LastSkipHosts.Should().BeTrue();

        vm.EditCommand.Execute(vm.Sites[0]);
        vm.SkipHosts = true;
        await vm.SaveCommand.ExecuteAsync(null);
        sites.LastSkipHosts.Should().BeTrue();
    }

    [Fact(DisplayName = "未注入包管理器时刷新 PHP 版本不抛异常")]
    public async Task RefreshPhpVersions_WithoutPackageManager_IsNoOp()
    {
        var vm = new SiteManagementViewModel(new StubSites());

        await vm.RefreshPhpVersionsCommand.ExecuteAsync(null);

        vm.PhpVersions.Should().BeEmpty();
    }

    [Fact(DisplayName = "域名粘贴整条 URL：取 hostname、端口回填并覆盖端口框")]
    public async Task Save_UrlInput_NormalizesHostAndOverridesPort()
    {
        var sites = new StubSites();
        var vm = new SiteManagementViewModel(sites)
        {
            Name = "https://Demo.TEST:8088/path?q=1#frag", Root = "/srv/demo", Port = 80,
        };

        await vm.SaveCommand.ExecuteAsync(null);

        var created = sites.Created.Single();
        created.Name.Should().Be("demo.test", "协议/路径/大小写都要归一");
        created.Port.Should().Be(8088, "URL 里写明的端口优先于端口框");
        vm.StatusText.Should().Be(string.Format(CultureInfo.CurrentCulture, UiStrings.SiteCreated, "demo.test"));
    }

    [Fact(DisplayName = "无协议头但带结尾斜杠：仍归一为域名，端口取表单值")]
    public async Task Save_TrailingSlashWithoutScheme_TrimsSlash()
    {
        var sites = new StubSites();
        var vm = new SiteManagementViewModel(sites) { Name = "demo.test/", Root = "/srv/demo", Port = 8080 };

        await vm.SaveCommand.ExecuteAsync(null);

        sites.Created.Single().Name.Should().Be("demo.test");
        sites.Created.Single().Port.Should().Be(8080);
    }

    [Fact(DisplayName = "协议相对地址（//host:port/）：解析出域名与端口")]
    public async Task Save_ProtocolRelativeUrl_ParsesHostAndPort()
    {
        var sites = new StubSites();
        var vm = new SiteManagementViewModel(sites) { Name = "//Demo.TEST:8443/x", Root = "/srv/demo", Port = 80 };

        await vm.SaveCommand.ExecuteAsync(null);

        var created = sites.Created.Single();
        created.Name.Should().Be("demo.test");
        created.Port.Should().Be(8443);
    }

    [Fact(DisplayName = "端口上边界：65535 原样保留")]
    public async Task Save_PortUpperBoundary_IsPreserved()
    {
        var sites = new StubSites();
        var vm = new SiteManagementViewModel(sites) { Name = "a.test", Root = "/srv/a", Port = 65535 };

        await vm.SaveCommand.ExecuteAsync(null);

        sites.Created.Single().Port.Should().Be(65535);
    }

    [Theory(DisplayName = "编辑时端口非正 → 回落 80")]
    [InlineData(0)]
    [InlineData(-1)]
    public async Task Save_EditNonPositivePort_FallsBackTo80(int port)
    {
        var sites = new StubSites();
        sites.Seed(new SiteSpec { Name = "demo.test", Root = "/srv/demo", Port = 8080 });
        var vm = new SiteManagementViewModel(sites);
        vm.EditCommand.Execute(vm.Sites[0]);

        vm.Port = port;
        await vm.SaveCommand.ExecuteAsync(null);

        sites.Updated.Single().Updated.Port.Should().Be(80);
    }

    [Fact(DisplayName = "PHP 版本：全空格存 null，带空格去空格")]
    public async Task Save_PhpVersion_NormalizesNullAndTrims()
    {
        var sites = new StubSites();
        var vm = new SiteManagementViewModel(sites) { Name = "a.test", Root = "/srv/a", PhpVersion = "   " };

        await vm.SaveCommand.ExecuteAsync(null);

        sites.Created.Single().PhpVersion.Should().BeNull();

        sites.Seed(new SiteSpec { Name = "b.test", Root = "/srv/b", Port = 80, PhpVersion = null });
        var vm2 = new SiteManagementViewModel(sites);
        vm2.EditCommand.Execute(vm2.Sites.Single(r => r.Name == "b.test"));
        vm2.PhpVersion = " 8.3.37 ";

        await vm2.SaveCommand.ExecuteAsync(null);

        sites.Updated.Single(u => u.Original == "b.test").Updated.PhpVersion.Should().Be("8.3.37");
    }

    [Fact(DisplayName = "空行参数：编辑/看配置不抛异常也不改状态")]
    public void NullRowCommands_AreIgnored()
    {
        var vm = new SiteManagementViewModel(new StubSites());

        vm.EditCommand.Execute(null);
        vm.ShowConfigCommand.Execute(null);

        vm.IsEditing.Should().BeFalse();
        vm.IsShowingConfig.Should().BeFalse();
        vm.StatusText.Should().BeEmpty();
    }

    [Fact(DisplayName = "取消编辑不关闭正在查看的配置编辑器")]
    public void CancelEdit_DoesNotCloseConfigEditor()
    {
        var sites = new StubSites { VhostConfig = "server { listen 80; }" };
        sites.Seed(new SiteSpec { Name = "demo.test", Root = "/srv/demo", Port = 80 });
        var vm = new SiteManagementViewModel(sites);
        vm.EditCommand.Execute(vm.Sites[0]);
        vm.ShowConfigCommand.Execute(vm.Sites[0]);

        vm.CancelEditCommand.Execute(null);

        vm.IsEditing.Should().BeFalse();
        vm.IsShowingConfig.Should().BeTrue("退出编辑与关闭配置是两件事");
        vm.ConfigSiteName.Should().Be("demo.test");
    }

    [Fact(DisplayName = "删除正在编辑的站点：只清编辑态，别的站点配置保持打开")]
    public async Task Delete_EditingSite_KeepsOtherConfigOpen()
    {
        var sites = new StubSites { VhostConfig = "server { listen 80; }" };
        sites.Seed(new SiteSpec { Name = "a.test", Root = "/srv/a", Port = 80 });
        sites.Seed(new SiteSpec { Name = "b.test", Root = "/srv/b", Port = 81 });
        var vm = new SiteManagementViewModel(sites);
        vm.EditCommand.Execute(vm.Sites.Single(r => r.Name == "a.test"));
        vm.ShowConfigCommand.Execute(vm.Sites.Single(r => r.Name == "b.test"));

        await vm.DeleteCommand.ExecuteAsync("a.test");

        vm.EditingName.Should().BeNull();
        vm.IsShowingConfig.Should().BeTrue();
        vm.ConfigSiteName.Should().Be("b.test");
    }

    [Fact(DisplayName = "先失败后成功打开配置 → 状态栏清掉上次错误")]
    public void ShowConfig_SuccessAfterFailure_ClearsStatus()
    {
        var sites = new StubSites(); // 先没有 conf
        sites.Seed(new SiteSpec { Name = "demo.test", Root = "/srv/demo", Port = 80 });
        var vm = new SiteManagementViewModel(sites);

        vm.ShowConfigCommand.Execute(vm.Sites[0]);
        vm.StatusText.Should().NotBeEmpty();
        vm.IsShowingConfig.Should().BeFalse();

        sites.VhostConfig = "server { listen 80; }";
        vm.ShowConfigCommand.Execute(vm.Sites[0]);

        vm.IsShowingConfig.Should().BeTrue();
        vm.StatusText.Should().BeEmpty();
    }

    private static OperationResult Fail(string code) =>
        OperationResult.Fail(new ErrorEnvelope { Code = new ErrorCode(code), Message = "boom" });

    // ---- 替身：站点管理面（不造 nginx 网关/证书/hosts）----

    private sealed class StubSites : ISiteAdmin
    {
        private readonly Dictionary<string, SiteSpec> _sites = new(StringComparer.OrdinalIgnoreCase);

        public List<SiteSpec> Created { get; } = new();
        public List<(string Original, SiteSpec Updated)> Updated { get; } = new();
        public List<string> Deleted { get; } = new();
        public List<(string Name, string Content)> SavedConfigs { get; } = new();
        public string? VhostConfig { get; set; }

        // 失败注入：默认全成功，各用例只改需要失败的那一个。
        public OperationResult CreateResult { get; set; } = OperationResult.Ok();
        public OperationResult UpdateResult { get; set; } = OperationResult.Ok();
        public OperationResult DeleteResult { get; set; } = OperationResult.Ok();
        public OperationResult SaveConfigResult { get; set; } = OperationResult.Ok();

        /// <summary>最近一次创建/更新收到的 skipHosts。</summary>
        public bool? LastSkipHosts { get; private set; }

        public void Seed(SiteSpec spec) => _sites[spec.Name] = spec;

        public void Remove(string name) => _sites.Remove(name);

        public IReadOnlyList<SiteSpec> ListSites() => _sites.Values.ToArray();

        public SiteSpec? FindSite(string name) => _sites.GetValueOrDefault(name);

        public Task<OperationResult> CreateSiteAsync(SiteSpec site, CancellationToken ct, bool skipHosts = false)
        {
            Created.Add(site);
            LastSkipHosts = skipHosts;
            if (!CreateResult.Succeeded)
                return Task.FromResult(CreateResult);
            _sites[site.Name] = site;
            return Task.FromResult(OperationResult.Ok());
        }

        public Task<OperationResult> UpdateSiteAsync(
            string originalName, Func<SiteSpec, SiteSpec> mutate, CancellationToken ct, bool skipHosts = false)
        {
            var updated = mutate(_sites[originalName]);
            Updated.Add((originalName, updated));
            LastSkipHosts = skipHosts;
            if (!UpdateResult.Succeeded)
                return Task.FromResult(UpdateResult);
            _sites.Remove(originalName);
            _sites[updated.Name] = updated;
            return Task.FromResult(OperationResult.Ok());
        }

        public Task<OperationResult> DeleteSiteAsync(string name, CancellationToken ct)
        {
            Deleted.Add(name);
            if (!DeleteResult.Succeeded)
                return Task.FromResult(DeleteResult);
            _sites.Remove(name);
            return Task.FromResult(OperationResult.Ok());
        }

        public string? GetVhostConfig(string name) => VhostConfig;

        public Task<OperationResult> SaveVhostConfigAsync(string name, string content, CancellationToken ct)
        {
            SavedConfigs.Add((name, content));
            if (!SaveConfigResult.Succeeded)
                return Task.FromResult(SaveConfigResult);
            VhostConfig = content;
            return Task.FromResult(OperationResult.Ok());
        }
    }
}
