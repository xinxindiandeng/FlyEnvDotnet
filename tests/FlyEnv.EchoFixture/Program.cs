// stdin 端到端夹具：逐行读标准输入 → 回显 "echo:<行>"。
// 约定（测试侧依赖这三条，改动即破坏契约）：
//   ① 每收到一行立即回显一行，且显式 Flush（重定向管道不 Flush 会攒到 4KB 才出去）；
//   ② 收到 exit → 以退出码 0 结束，用于验证"正常退出"路径；
//   ③ EOF（stdin 关闭）同样以 0 结束，避免测试忘记 exit 时进程悬挂。
// 只做这一件事：不加命令行参数、不读环境变量、不写文件。
while (Console.In.ReadLine() is { } line)
{
    if (line == "exit")
        return 0;

    Console.Out.WriteLine($"echo:{line}");
    Console.Out.Flush();
}

return 0;
