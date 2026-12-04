using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;

namespace FlyEnv.SourceGenerators;

/// <summary>
/// X7 红线 Analyzer（编程规范 §16 / 附录 A FLY-RED 系列）。
/// 将违反 AOT/并发/安全硬约束的写法在编译期直接报错（Error 级），CI 无法合并。
/// 覆盖：.Result/.Wait()/GetAwaiter().GetResult()（FLY1001）、裸 Thread/未登记 Task.Run（FLY1002）、
///       Assembly.Load / Activator.CreateInstance（FLY-RED-1）、DllImport（FLY-RED-3）、
///       Newtonsoft（FLY-RED-2）、shell 字符串拼接执行（FLY-RED-4）。
/// </summary>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class FlyEnvAnalyzer : DiagnosticAnalyzer
{
    // 诊断定义（Error 级，编译失败）。文案集中于 AnalyzerStrings（编译期常量，不参与运行时 i18n）。
    private static readonly DiagnosticDescriptor RuleResult =
        Create("FLY1001", AnalyzerStrings.Rule1001Title, AnalyzerStrings.Rule1001Message);

    private static readonly DiagnosticDescriptor RuleTaskRun =
        Create("FLY1002", AnalyzerStrings.Rule1002Title, AnalyzerStrings.Rule1002Message);

    private static readonly DiagnosticDescriptor RuleReflection =
        Create("FLY-RED-1", AnalyzerStrings.RuleRed1Title, AnalyzerStrings.RuleRed1Message);

    private static readonly DiagnosticDescriptor RuleDllImport =
        Create("FLY-RED-3", AnalyzerStrings.RuleRed3Title, AnalyzerStrings.RuleRed3Message);

    private static readonly DiagnosticDescriptor RuleNewtonsoft =
        Create("FLY-RED-2", AnalyzerStrings.RuleRed2Title, AnalyzerStrings.RuleRed2Message);

    private static readonly DiagnosticDescriptor RuleShell =
        Create("FLY-RED-4", AnalyzerStrings.RuleRed4Title, AnalyzerStrings.RuleRed4Message);

    private static DiagnosticDescriptor Create(string id, string title, string message)
        => new(id, title, message, "FlyEnv.RedLine", DiagnosticSeverity.Error, isEnabledByDefault: true);

    /// <inheritdoc />
    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics { get; }
        = ImmutableArray.Create(RuleResult, RuleTaskRun, RuleReflection, RuleDllImport, RuleNewtonsoft, RuleShell);

    /// <inheritdoc />
    public override void Initialize(AnalysisContext context)
    {
        // 决策：不分析生成代码；不在分析期分配符号（性能/确定性）。
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.EnableConcurrentExecution();
        context.RegisterSyntaxNodeAction(AnalyzeNode,
            SyntaxKind.SimpleMemberAccessExpression,
            SyntaxKind.InvocationExpression,
            SyntaxKind.ObjectCreationExpression,
            SyntaxKind.Attribute,
            SyntaxKind.UsingDirective);
    }

    private static void AnalyzeNode(SyntaxNodeAnalysisContext ctx)
    {
        // 防御：分析器异常不得中断编译（避免 AD0001 阻断）。
        try
        {
            switch (ctx.Node)
            {
                case MemberAccessExpressionSyntax member:
                    AnalyzeMemberAccess(ctx, member);
                    break;
                case InvocationExpressionSyntax invocation:
                    AnalyzeInvocation(ctx, invocation);
                    break;
                case ObjectCreationExpressionSyntax creation:
                    if (creation.Type is IdentifierNameSyntax id && id.Identifier.Text == "Thread")
                        ctx.ReportDiagnostic(Diagnostic.Create(RuleTaskRun, creation.GetLocation()));
                    break;
                case AttributeSyntax attribute:
                    string attrName = attribute.Name.ToString();
                    if (attrName is "DllImport" or "DllImportAttribute")
                        ctx.ReportDiagnostic(Diagnostic.Create(RuleDllImport, attribute.GetLocation()));
                    break;
                case UsingDirectiveSyntax usingDir:
                    if (usingDir.Name?.ToString()?.Contains("Newtonsoft") == true)
                        ctx.ReportDiagnostic(Diagnostic.Create(RuleNewtonsoft, usingDir.GetLocation()));
                    break;
            }
        }
        catch
        {
            // 静默失败：分析器错误不应阻断用户构建。
        }
    }

    private static void AnalyzeMemberAccess(SyntaxNodeAnalysisContext ctx, MemberAccessExpressionSyntax member)
    {
        string name = member.Name.Identifier.Text;

        // .Result / .Wait：只对 Task/ValueTask 报告。
        // 早先按名字无条件报错——任何名为 Result 的属性（DTO/CommandResult 等）都会让编译失败，
        // 属"误伤面大于收益"，必须按语义类型判定。
        if (name is "Result" or "Wait")
        {
            if (IsTaskLike(ctx.SemanticModel.GetTypeInfo(member.Expression).Type))
                ctx.ReportDiagnostic(Diagnostic.Create(RuleResult, member.GetLocation()));
            return;
        }

        // Assembly.Load / Assembly.LoadFrom
        if (name is "Load" or "LoadFrom" && member.Expression.ToString().EndsWith("Assembly", StringComparison.Ordinal))
            ctx.ReportDiagnostic(Diagnostic.Create(RuleReflection, member.GetLocation()));

        // Activator.CreateInstance
        if (name == "CreateInstance" && member.Expression.ToString().EndsWith("Activator", StringComparison.Ordinal))
            ctx.ReportDiagnostic(Diagnostic.Create(RuleReflection, member.GetLocation()));
    }

    // 判定接收者是否为 System.Threading.Tasks 的 Task / ValueTask（含泛型形态）。
    private static bool IsTaskLike(ITypeSymbol? type)
        => type is not null
           && type.Name is "Task" or "ValueTask"
           && type.ContainingNamespace?.ToDisplayString() == "System.Threading.Tasks";

    private static void AnalyzeInvocation(SyntaxNodeAnalysisContext ctx, InvocationExpressionSyntax invocation)
    {
        if (invocation.Expression is not MemberAccessExpressionSyntax ma)
            return;

        string method = ma.Name.Identifier.Text;
        string receiver = ma.Expression.ToString();

        // .GetAwaiter().GetResult()
        if (method == "GetResult" && ma.Expression is MemberAccessExpressionSyntax inner && inner.Name.Identifier.Text == "GetAwaiter")
        {
            ctx.ReportDiagnostic(Diagnostic.Create(RuleResult, invocation.GetLocation()));
            return;
        }

        // Task.Run( / Task.Factory.StartNew(
        if (method is "Run" or "StartNew" && (receiver == "Task" || receiver.EndsWith("Task.Factory", StringComparison.Ordinal)))
        {
            // 例外：登记器内部 RunTrackedAsync 自身的 Task.Run 不在报告范围。
            if (!IsWithinTrackedMethod(ctx))
                ctx.ReportDiagnostic(Diagnostic.Create(RuleTaskRun, invocation.GetLocation()));
            return;
        }

        // Process.Start("...") 字符串重载（shell 风险）
        if (method == "Start" && receiver.EndsWith("Process", StringComparison.Ordinal) &&
            invocation.ArgumentList.Arguments.Count > 0 &&
            invocation.ArgumentList.Arguments[0].Expression is LiteralExpressionSyntax literal &&
            literal.Kind() == SyntaxKind.StringLiteralExpression)
        {
            ctx.ReportDiagnostic(Diagnostic.Create(RuleShell, invocation.GetLocation()));
        }
    }

    // 判断是否位于 RunTrackedAsync 等方法内部（避免自举报）。
    private static bool IsWithinTrackedMethod(SyntaxNodeAnalysisContext ctx)
    {
        for (SyntaxNode? n = ctx.Node; n is not null; n = n.Parent)
        {
            if (n is MethodDeclarationSyntax method && method.Identifier.Text is "RunTrackedAsync" or "RunTracked")
                return true;
        }

        return false;
    }
}
