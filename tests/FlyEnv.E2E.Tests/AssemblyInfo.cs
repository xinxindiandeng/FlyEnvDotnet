// E2E 一律串行：同一台机器上并行起多个 web/mysql 会互相抢端口与磁盘，
// 失败原因会从"产品缺陷"退化成"资源竞争"，而那种红没有诊断价值——
// 它只会训练人"这条腿红了也正常"，等于把门禁关掉。
[assembly: CollectionBehavior(DisableTestParallelization = true)]
