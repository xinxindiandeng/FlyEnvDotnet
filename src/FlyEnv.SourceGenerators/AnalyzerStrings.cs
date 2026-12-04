namespace FlyEnv.SourceGenerators;

/// <summary>
/// 编译期诊断与生成代码文案常量（集中维护，避免散落硬编码）。
/// 注：SourceGenerators 为 netstandard2.0 编译期工程，不能引用 Core，故不进运行时 StringCatalog；
/// 这些文案仅面向开发者/CI（非最终用户），保持 const 即可（i18n 不适用于编译期诊断）。
/// </summary>
internal static class AnalyzerStrings
{
    /// <summary>FLY1001 标题：禁止同步阻塞异步。</summary>
    public const string Rule1001Title = "禁止同步阻塞异步（.Result/.Wait()/GetAwaiter().GetResult()）";

    /// <summary>FLY1001 消息。</summary>
    public const string Rule1001Message = "同步阻塞异步会导致死锁且违反结构化并发（P10）。应使用 await 并传播 CancellationToken。";

    /// <summary>FLY1002 标题：禁止裸后台线程。</summary>
    public const string Rule1002Title = "禁止裸 Task.Run / Task.Factory.StartNew / new Thread";

    /// <summary>FLY1002 消息。</summary>
    public const string Rule1002Message = "后台任务须经 IBackgroundTaskRegistry.RunTrackedAsync 登记（P10 FLY1003）。";

    /// <summary>FLY-RED-1 标题：禁止反射加载。</summary>
    public const string RuleRed1Title = "禁止 Assembly.Load / Activator.CreateInstance(Type)";

    /// <summary>FLY-RED-1 消息。</summary>
    public const string RuleRed1Message = "反射加载违反 AOT（FLY-RED-1）。模块激活走源生成注册表。";

    /// <summary>FLY-RED-2 标题：禁止 Newtonsoft。</summary>
    public const string RuleRed2Title = "禁止 Newtonsoft.Json";

    /// <summary>FLY-RED-2 消息。</summary>
    public const string RuleRed2Message = "JSON 须用 System.Text.Json 源生成上下文（FLY-RED-2）。";

    /// <summary>FLY-RED-3 标题：禁止 DllImport。</summary>
    public const string RuleRed3Title = "禁止 DllImport";

    /// <summary>FLY-RED-3 消息。</summary>
    public const string RuleRed3Message = "P/Invoke 须用 LibraryImport / CsWin32 源生成（FLY-RED-3）。";

    /// <summary>FLY-RED-4 标题：禁止 shell 拼接。</summary>
    public const string RuleRed4Title = "禁止 shell 字符串拼接执行";

    /// <summary>FLY-RED-4 消息。</summary>
    public const string RuleRed4Message = "外部命令须用 ProcessStartInfo.ArgumentList（参数数组），禁止 cmd/c + 拼接（FLY-RED-4）。";

    /// <summary>生成代码：模块注册表类 XML 注释。</summary>
    public const string GeneratedRegistryDoc = "/// <summary>X7 源生成：扫描 [ServiceModule] 生成的模块注册表（P7 单一事实源）。</summary>";

    /// <summary>生成代码：全部模块描述符方法 XML 注释。</summary>
    public const string GeneratedAllDoc = "    /// <summary>返回全部已声明模块描述符（编译期生成，不可变）。</summary>";
}
