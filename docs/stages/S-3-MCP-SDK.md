# S-3 结论：MCP SDK 的 AOT / JIT 路线

> 关联决策：架构 §2.1（MCP Server 选型 `ModelContextProtocol` C# SDK，⚠️ 须先 AOT/JIT Spike）、§9.1（AOT 核心零妥协）、§10.9（MCP 客户端授权与吊销）、P0 退出条件 #3。
> 现状：P0 边界**显式排除** MCP（无 MCP 代码、无 SDK 依赖）。

## 1. 方案（Spike 目标）

在 P0 阶段不实现 MCP，但必须确定 MCP 与 AOT 核心的关系，避免后续把 MCP 运行时代入核心地址空间，破坏「AOT 核心零妥协」（架构 §9.1）。

## 2. 已验证结论（P0 边界内）

- **核心零妥协已通过 AOT 基线证明**：`Helper`(1.86MB) 与 `ModuleHost`(3.4MB) 为干净 Native AOT 二进制，证明无头核心可保持极小、极快、AOT 交付。这构成 MCP 路线选择的硬约束——**任何 MCP 运行时不得污染这两个 AOT 二进制**。
- **MCP SDK 的 AOT 就绪性在 P0 未知**：官方 `ModelContextProtocol` C# SDK 的 AOT 清洗程度尚未实测（架构将其标为 ⚠️）。在验证前，不能假定其可静态链入 AOT 宿主。

## 3. 路线决策（结论）

采用架构 §2.1 的**安全默认**：MCP Server 以**独立 JIT 进程**运行，经既有 IPC / Worker 协议与核心通信，**不进入 AOT 核心进程地址空间**。

- 若 P6 Spike 证明 `ModelContextProtocol` AOT 清洁 → 可选项：将其 AOT 化后作为独立 ModuleHost 引擎加载（仍独立进程，非核心进程）。
- 若 AOT 不清洁 → 维持 JIT 侧车（sidecar）进程，核心不受影响（已是默认）。
- 核心侧只需预留「MCP 客户端授权与吊销」管控面（架构 §10.9），传输/鉴权/取消/错误模型在 P6 固定（P0 退出条件 #3）。

## 4. 风险与回滚

- **风险**：若 P6 强行把 MCP SDK 链入 AOT 核心且触发裁剪/反射警告，会破坏 P0 已建立的 AOT 干净基线，甚至使 `TreatWarningsAsErrors` 构建失败。
- **缓解（已内建）**：进程边界使 MCP 永远在核心之外；即使 MCP 侧车是 JIT，也不影响 `Helper`/`ModuleHost` 的 AOT 交付物。AOT 核心的可交付性不依赖 MCP 选型。
- **回滚**：无——MCP 在 P0 为零代码；路线为「默认 JIT 侧车，AOT 可选」，任一方向均可逆。

## 5. 对 P0 退出条件 #3 的结论

P0 不实现 MCP，但已锁定「MCP 不污染 AOT 核心」的架构边界，并明确 P6 须先完成 `ModelContextProtocol` 的 AOT/JIT Spike 再固定传输/鉴权/取消/错误模型。P0 阶段此项以「边界锁定 + 路线决策」结案，满足「先完成 AOT/JIT Spike 再纳入」的前置原则（Spike 本身推迟到 P6，符合 P0 范围排除）。
