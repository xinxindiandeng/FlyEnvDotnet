using FlyEnv.Core.Localization;

namespace FlyEnv.Ui;

/// <summary>
/// 自定义模块页文案访问器（customer-modules.json 声明模块的页面）。
/// 文案正文在 <c>Lang/*.json</c>；其余复用通用页签/按钮 key（配置/日志/启动/停止/加载）。
/// </summary>
internal static partial class UiStrings
{
    /// <summary>「执行项」页签标题。</summary>
    public static string CustomerTabItems => StringCatalog.Get("ui.customer.tabItems");

    /// <summary>「执行」按钮（一次性命令）。</summary>
    public static string CustomerBtnRun => StringCatalog.Get("ui.customer.btnRun");

    /// <summary>无执行项时的占位。</summary>
    public static string CustomerEmpty => StringCatalog.Get("ui.customer.empty");

    /// <summary>未配置路径时的占位。</summary>
    public static string CustomerNoPath => StringCatalog.Get("ui.customer.noPath");

    /// <summary>运行中状态。</summary>
    public static string CustomerRunning => StringCatalog.Get("ui.customer.running");

    /// <summary>已停止状态。</summary>
    public static string CustomerStopped => StringCatalog.Get("ui.customer.stopped");

    /// <summary>读取失败（{0}=原因）。</summary>
    public static string CustomerLoadFailed => StringCatalog.Get("ui.customer.loadFailed");

    // ---- 管理页（图形化增删改；2026-11-30 第二批） ----

    /// <summary>全局页标题：自定义模块。</summary>
    public static string CustomerManage => StringCatalog.Get("ui.customer.manage");

    /// <summary>管理页说明。</summary>
    public static string CustomerManageHint => StringCatalog.Get("ui.customer.manageHint");

    /// <summary>「新建」按钮。</summary>
    public static string CustomerBtnNew => StringCatalog.Get("ui.customer.btnNew");

    /// <summary>「编辑」按钮。</summary>
    public static string CustomerBtnEdit => StringCatalog.Get("ui.customer.btnEdit");

    /// <summary>「删除」按钮（二次确认）。</summary>
    public static string CustomerBtnDelete => StringCatalog.Get("ui.customer.btnDelete");

    /// <summary>「保存」按钮。</summary>
    public static string CustomerBtnSave => StringCatalog.Get("ui.customer.btnSave");

    /// <summary>「取消」按钮。</summary>
    public static string CustomerBtnCancel => StringCatalog.Get("ui.customer.btnCancel");

    /// <summary>「添加执行项」按钮。</summary>
    public static string CustomerBtnAddItem => StringCatalog.Get("ui.customer.btnAddItem");

    /// <summary>「移除」执行项按钮。</summary>
    public static string CustomerBtnRemoveItem => StringCatalog.Get("ui.customer.btnRemoveItem");

    /// <summary>字段：模块标识。</summary>
    public static string CustomerFieldId => StringCatalog.Get("ui.customer.fieldId");

    /// <summary>字段：显示名。</summary>
    public static string CustomerFieldLabel => StringCatalog.Get("ui.customer.fieldLabel");

    /// <summary>字段：互斥运行。</summary>
    public static string CustomerFieldOnlyRunOne => StringCatalog.Get("ui.customer.fieldOnlyRunOne");

    /// <summary>字段：执行项标识。</summary>
    public static string CustomerFieldItemId => StringCatalog.Get("ui.customer.fieldItemId");

    /// <summary>字段：执行项名称。</summary>
    public static string CustomerFieldItemName => StringCatalog.Get("ui.customer.fieldItemName");

    /// <summary>字段：命令。</summary>
    public static string CustomerFieldCommand => StringCatalog.Get("ui.customer.fieldCommand");

    /// <summary>字段：脚本文件。</summary>
    public static string CustomerFieldCommandFile => StringCatalog.Get("ui.customer.fieldCommandFile");

    /// <summary>字段：使用脚本文件（命令来源切换）。</summary>
    public static string CustomerFieldFileMode => StringCatalog.Get("ui.customer.fieldFileMode");

    /// <summary>字段：作为服务。</summary>
    public static string CustomerFieldIsService => StringCatalog.Get("ui.customer.fieldIsService");

    /// <summary>字段：需要管理员权限。</summary>
    public static string CustomerFieldIsSudo => StringCatalog.Get("ui.customer.fieldIsSudo");

    /// <summary>徽标：需要管理员（当前进程已是管理员）。</summary>
    public static string CustomerSudoBadge => StringCatalog.Get("ui.customer.sudoBadge");

    /// <summary>徽标：需要管理员（执行时会弹 UAC）。</summary>
    public static string CustomerSudoBadgePending => StringCatalog.Get("ui.customer.sudoBadgePending");

    /// <summary>徽标：需要管理员，但当前平台不支持单次提权。</summary>
    public static string CustomerSudoBadgeUnsupported => StringCatalog.Get("ui.customer.sudoBadgeUnsupported");

    /// <summary>按钮：以管理员身份重启应用。</summary>
    public static string CustomerSudoRestart => StringCatalog.Get("ui.customer.sudoRestart");

    /// <summary>提示：以管理员重启的影响。</summary>
    public static string CustomerSudoRestartTip => StringCatalog.Get("ui.customer.sudoRestartTip");

    /// <summary>提示：勾选「需要管理员权限」意味着什么。</summary>
    public static string CustomerSudoFieldHint => StringCatalog.Get("ui.customer.sudoFieldHint");

    /// <summary>字段：PID 文件。</summary>
    public static string CustomerFieldPidPath => StringCatalog.Get("ui.customer.fieldPidPath");

    /// <summary>字段：说明。</summary>
    public static string CustomerFieldComment => StringCatalog.Get("ui.customer.fieldComment");

    /// <summary>字段：配置文件（多行）。</summary>
    public static string CustomerFieldConfigPaths => StringCatalog.Get("ui.customer.fieldConfigPaths");

    /// <summary>字段：日志文件（多行）。</summary>
    public static string CustomerFieldLogPaths => StringCatalog.Get("ui.customer.fieldLogPaths");

    /// <summary>字段：执行项级配置文件/日志文件（折叠区标题）。</summary>
    public static string CustomerFieldItemPaths => StringCatalog.Get("ui.customer.fieldItemPaths");

    /// <summary>保存成功（{0}=显示名）。</summary>
    public static string CustomerSaved => StringCatalog.Get("ui.customer.saved");

    /// <summary>保存失败（{0}=原因）。</summary>
    public static string CustomerSaveFailed => StringCatalog.Get("ui.customer.saveFailed");

    /// <summary>标识被占用（{0}=标识）。</summary>
    public static string CustomerIdTaken => StringCatalog.Get("ui.customer.idTaken");

    /// <summary>运行时注册失败（{0}=标识）。</summary>
    public static string CustomerApplyFailed => StringCatalog.Get("ui.customer.applyFailed");

    /// <summary>校验未通过（{0}=问题摘要）。</summary>
    public static string CustomerValidateFailed => StringCatalog.Get("ui.customer.validateFailed");

    /// <summary>问题：标识非法。</summary>
    public static string CustomerIssueId => StringCatalog.Get("ui.customer.issueId");

    /// <summary>问题：标识重复。</summary>
    public static string CustomerIssueDuplicate => StringCatalog.Get("ui.customer.issueDuplicate");

    /// <summary>问题：显示名为空。</summary>
    public static string CustomerIssueLabel => StringCatalog.Get("ui.customer.issueLabel");

    /// <summary>问题：执行项标识非法/重复。</summary>
    public static string CustomerIssueItemId => StringCatalog.Get("ui.customer.issueItemId");

    /// <summary>问题：命令为空。</summary>
    public static string CustomerIssueCommand => StringCatalog.Get("ui.customer.issueCommand");

    /// <summary>问题：条目数量超限。</summary>
    public static string CustomerIssueTooMany => StringCatalog.Get("ui.customer.issueTooMany");

    /// <summary>删除二次确认（{0}=显示名）。</summary>
    public static string CustomerConfirmDelete => StringCatalog.Get("ui.customer.confirmDelete");

    /// <summary>删除成功（{0}=显示名）。</summary>
    public static string CustomerDeleted => StringCatalog.Get("ui.customer.deleted");

    /// <summary>未选中模块。</summary>
    public static string CustomerNoSelection => StringCatalog.Get("ui.customer.noSelection");

    /// <summary>编辑器标题：新建。</summary>
    public static string CustomerEditorNew => StringCatalog.Get("ui.customer.editorNew");

    /// <summary>编辑器标题：编辑（{0}=显示名）。</summary>
    public static string CustomerEditorEdit => StringCatalog.Get("ui.customer.editorEdit");

    /// <summary>列表为空占位。</summary>
    public static string CustomerManagerEmpty => StringCatalog.Get("ui.customer.managerEmpty");

    /// <summary>定义文件路径未知（无法保存）。</summary>
    public static string CustomerNoDefinitionPath => StringCatalog.Get("ui.customer.noDefinitionPath");

    // ---- 配置/日志图形化编辑（E-1；2026-12-01） ----

    /// <summary>配置已保存（{0}=时间）。</summary>
    public static string CustomerConfigSaved => StringCatalog.Get("ui.customer.configSaved");

    /// <summary>配置已保存，且磁盘文件在编辑期间被外部改过（{0}=路径）。</summary>
    public static string CustomerConfigSavedOverwritten => StringCatalog.Get("ui.customer.configSavedOverwritten");

    /// <summary>已还原到上次保存/加载的内容。</summary>
    public static string CustomerConfigReverted => StringCatalog.Get("ui.customer.configReverted");

    /// <summary>文件过大未加载（{0}=大小）。</summary>
    public static string CustomerConfigTooLarge => StringCatalog.Get("ui.customer.configTooLarge");

    /// <summary>文件较大、可编辑但可能卡顿（{0}=大小）。</summary>
    public static string CustomerConfigLarge => StringCatalog.Get("ui.customer.configLarge");

    /// <summary>文件疑似非 UTF-8，按只读展示（写回会丢字符）。</summary>
    public static string CustomerConfigLossy => StringCatalog.Get("ui.customer.configLossy");

    /// <summary>「还原」按钮。</summary>
    public static string BtnRevert => StringCatalog.Get("ui.btn.revert");

    /// <summary>有未保存修改（脏标记提示）。</summary>
    public static string CustomerUnsaved => StringCatalog.Get("ui.customer.unsaved");
}
