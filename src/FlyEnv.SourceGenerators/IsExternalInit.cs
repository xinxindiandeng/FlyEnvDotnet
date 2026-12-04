// 源码生成器目标 netstandard2.0 缺少 IsExternalInit（C# 9+ init/record 需要）。
// 此 polyfill 仅编译期使用，不进运行时。
namespace System.Runtime.CompilerServices
{
    using System.ComponentModel;

    [EditorBrowsable(EditorBrowsableState.Never)]
    internal static class IsExternalInit
    {
    }
}
