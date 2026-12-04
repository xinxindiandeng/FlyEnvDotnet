using System.Globalization;
using FlyEnv.Application.Sites;
using FlyEnv.Core.Errors;
using FlyEnv.Core.Sites;
using FlyEnv.Ui.ViewModels;

namespace FlyEnv.Ui.Tests;

/// <summary>
/// 站点页 VM 的「编辑」路径（P8 界面 02 ext:site）。
/// 重点不在"能改" —— 而在**只改表单上有的字段**：
/// 表单没有 PHP 版本/别名输入框，若保存时拼一份全新的 SiteSpec，这些字段会被静默清空。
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
        updated.PhpVersion.Should().Be("8.3", "表单上没有 PHP 版本，保存不该把它清掉");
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

    // ---- 替身：站点管理面（不造 nginx 网关/证书/hosts）----

    private sealed class StubSites : ISiteAdmin
    {
        private readonly Dictionary<string, SiteSpec> _sites = new(StringComparer.OrdinalIgnoreCase);

        public List<SiteSpec> Created { get; } = new();
        public List<(string Original, SiteSpec Updated)> Updated { get; } = new();
        public List<string> Deleted { get; } = new();

        public void Seed(SiteSpec spec) => _sites[spec.Name] = spec;

        public void Remove(string name) => _sites.Remove(name);

        public IReadOnlyList<SiteSpec> ListSites() => _sites.Values.ToArray();

        public SiteSpec? FindSite(string name) => _sites.GetValueOrDefault(name);

        public Task<OperationResult> CreateSiteAsync(SiteSpec site, CancellationToken ct, bool skipHosts = false)
        {
            Created.Add(site);
            _sites[site.Name] = site;
            return Task.FromResult(OperationResult.Ok());
        }

        public Task<OperationResult> UpdateSiteAsync(
            string originalName, Func<SiteSpec, SiteSpec> mutate, CancellationToken ct, bool skipHosts = false)
        {
            var updated = mutate(_sites[originalName]);
            Updated.Add((originalName, updated));
            _sites.Remove(originalName);
            _sites[updated.Name] = updated;
            return Task.FromResult(OperationResult.Ok());
        }

        public Task<OperationResult> DeleteSiteAsync(string name, CancellationToken ct)
        {
            Deleted.Add(name);
            _sites.Remove(name);
            return Task.FromResult(OperationResult.Ok());
        }
    }
}
