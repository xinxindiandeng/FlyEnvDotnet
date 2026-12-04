using System.Collections.Immutable;
using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;

namespace FlyEnv.SourceGenerators;

/// <summary>
/// X7 源生成器（之一）：模块注册表生成（开发文档 X7 / P7 单一事实源）。
/// 扫描全部 [FlyEnv.Core.ModuleContracts.ServiceModule] 标记的类，
/// 在编译期生成不可变的模块描述符列表，替代原始 FlyEnv 的 BaseManager if-else 分发链。
/// 生成物位于 FlyEnv.Modules.Generated，由 A6 注册表消费。
/// </summary>
[Generator(LanguageNames.CSharp)]
public sealed class ModuleCatalogGenerator : IIncrementalGenerator
{
    // 特性全名（元数据名），ForAttributeWithMetadataName 据此精确匹配。
    private const string AttributeMetadataName = "FlyEnv.Core.ModuleContracts.ServiceModuleAttribute";

    /// <inheritdoc />
    public void Initialize(IncrementalGeneratorInitializationContext context)
    {
        // 决策：用 ForAttributeWithMetadataName 精确匹配，避免全语法树扫描（AOT/性能）。
        IncrementalValuesProvider<RawModule> modules = context.SyntaxProvider
            .ForAttributeWithMetadataName(
                AttributeMetadataName,
                predicate: static (node, _) => node is ClassDeclarationSyntax,
                transform: static (ctx, _) => Transform(ctx))
            .Where(static m => m is not null)
            .Select(static (m, _) => m!);

        // 决策：注册表只允许在 FlyEnv.Modules 编译时产出（P8 修复）。
        // 此前 Desktop/ModuleHost 也挂 Analyzer → 各自生成一份空表（其语法树无 [ServiceModule]），
        // 且生成类为 internal → Modules.dll 的真表跨程序集不可见，导致 desktop 模块数 0。
        // 按程序集名在 Emit 内过滤：非 FlyEnv.Modules 编译**不产出**（避免空类与真表冲突）；
        // 消费方（Desktop/ModuleHost）经引用 Modules.dll 使用 public 生成类；
        // FLY 红线分析器仍全工程生效（同源，不受影响）。
        IncrementalValueProvider<(ImmutableArray<RawModule> Modules, string? AssemblyName)> collected = modules
            .Collect()
            .Combine(context.CompilationProvider.Select(static (c, _) => c.AssemblyName));

        context.RegisterSourceOutput(collected, static (spc, pair) => Emit(spc, pair.Modules, pair.AssemblyName));
    }

    // 编译期提取的模块原始信息。
    // 平台/启动事实（支持平台、启动模板、端口、bin 布局）属运行期 PlatformProfile.json，
    // 特性只承载编译期注册所需信息（P1-4 单一事实源）。
    private sealed record RawModule(
        string TypeFullName,
        string Flag,
        string CategoryLiteral,
        string DisplayName,
        bool IsService,
        int Order);

    private static RawModule? Transform(GeneratorAttributeSyntaxContext ctx)
    {
        if (ctx.TargetSymbol is not INamedTypeSymbol classSymbol)
            return null;

        // 找到匹配的 [ServiceModule] 特性数据（此处 Attributes 已是该元数据名的集合）。
        AttributeData? attribute = null;
        foreach (AttributeData a in ctx.Attributes)
        {
            if (a.AttributeClass?.ToDisplayString() == AttributeMetadataName)
            {
                attribute = a;
                break;
            }
        }

        if (attribute is null || attribute.AttributeConstructor is null)
            return null;

        // 构造参数顺序：flag(string), category(ModuleCategory)。
        if (attribute.ConstructorArguments.Length < 2)
            return null;

        string flag = attribute.ConstructorArguments[0].Value?.ToString() ?? string.Empty;
        INamedTypeSymbol? categoryEnum = attribute.AttributeConstructor.Parameters[1].Type as INamedTypeSymbol;
        string? categoryField = GetEnumFieldName(categoryEnum, attribute.ConstructorArguments[1].Value);
        // 决策：枚举成员需带类型前缀（ModuleCategory.X），生成文件已 using 该命名空间。
        string? categoryLiteral = categoryField is null ? null : $"{categoryEnum!.Name}.{categoryField}";
        if (categoryLiteral is null)
            return null;

        // 可选元数据：DisplayName（UI 显示名）/ IsService（是否可启停）/ Order（显式排序，P1-1）。
        // 走特性命名参数而非平行清单，保持 X7 单一事实源。
        string displayName = string.Empty;
        bool isService = true;
        int order = int.MaxValue;
        foreach (var named in attribute.NamedArguments)
        {
            if (named.Key == "DisplayName")
                displayName = named.Value.Value?.ToString() ?? string.Empty;
            else if (named.Key == "IsService" && named.Value.Value is bool serviceFlag)
                isService = serviceFlag;
            else if (named.Key == "Order" && named.Value.Value is int orderValue)
                order = orderValue;
        }

        return new RawModule(classSymbol.ToDisplayString(), flag, categoryLiteral, displayName, isService, order);
    }

    // 将枚举底层值映射回字段名（如 7 -> "Language"）。
    private static string? GetEnumFieldName(ISymbol? enumType, object? value)
    {
        if (enumType is not INamedTypeSymbol named)
            return null;
        foreach (ISymbol member in named.GetMembers())
        {
            if (member is not IFieldSymbol field)
                continue;
            // 决策：ConstantValue 在本 Roslyn 版本静态类型为 object（枚举底层值或 null），
            // 直接按值比较；非枚举字段为 null 会被 Equals 跳过。
            if (Equals(field.ConstantValue, value))
                return field.Name;
        }

        return null;
    }

    private static void Emit(SourceProductionContext spc, ImmutableArray<RawModule> modules, string? assemblyName)
    {
        // P8 修复：仅 FlyEnv.Modules 项目产出注册表；其余编译（Desktop/ModuleHost 等）不产出，
        // 避免空类遮蔽 Modules.dll 中的真表（internal→public 后跨程序集可见）。
        if (assemblyName != "FlyEnv.Modules")
            return;

        StringBuilder sb = new();
        sb.AppendLine("// <auto-generated/>");
        sb.AppendLine("#nullable enable");
        sb.AppendLine("using System.Collections.Generic;");
        sb.AppendLine("using FlyEnv.Core.ModuleContracts;");
        sb.AppendLine("using FlyEnv.Core.Platform;");
        sb.AppendLine("namespace FlyEnv.Modules.Generated;");
        sb.AppendLine();
        sb.AppendLine(AnalyzerStrings.GeneratedRegistryDoc);
        sb.AppendLine("public static class ModuleCatalogGenerated");
        sb.AppendLine("{");
        sb.AppendLine(AnalyzerStrings.GeneratedAllDoc);
        sb.AppendLine("    public static IReadOnlyList<ModuleDescriptor> GeneratedModules()");
        sb.AppendLine("    {");
        sb.AppendLine("        return new List<ModuleDescriptor>");
        sb.AppendLine("        {");

        foreach (RawModule m in modules)
        {
            string displayName = m.DisplayName.Length == 0
                ? string.Empty
                : $", DisplayName = \"{Escape(m.DisplayName)}\"";
            string order = m.Order == int.MaxValue
                ? string.Empty
                : $", Order = {m.Order}";
            sb.AppendLine($"            new ModuleDescriptor {{ Flag = new ModuleFlag(\"{m.Flag}\"), Category = {m.CategoryLiteral}, ImplementationType = \"{m.TypeFullName}\", IsService = {(m.IsService ? "true" : "false")}{displayName}{order} }},");
        }

        sb.AppendLine("        };");
        sb.AppendLine("    }");
        sb.AppendLine("}");

        spc.AddSource("ModuleCatalogGenerated.cs", SourceText.From(sb.ToString(), Encoding.UTF8));
    }

    // C# 字符串字面量转义（显示名可能含引号/反斜杠）。
    private static string Escape(string value)
        => value.Replace("\\", "\\\\").Replace("\"", "\\\"");
}
