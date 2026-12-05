using Xunit;

// 全流程用例会真起进程、真绑端口、真写磁盘：并行跑会互相抢端口、互相看到对方的
// 残留进程，失败还会变成"偶发"。这里显式串行——确定性比跑得快重要。
[assembly: CollectionBehavior(DisableTestParallelization = true)]
