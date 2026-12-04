# S-2 结论：IPC 与执行隔离

> 关联决策：架构 §9（统一 ModuleHost 编排）、§10.1–10.7（IPC 鉴权/最小权限）、§12.4（背压）、D2（IPC 协议）、P0 退出条件 #2。
> 验证手段：契约测试（`tests/FlyEnv.Core.Tests`、`tests/FlyEnv.Application.Tests`）+ 代码评审 + 全量构建。

## 1. 方案（Spike 目标）

建立一套 AOT 安全、背压可控、可被鉴权的 IPC；并用「独立进程 + Helper 特权代理」实现最小执行隔离（S1 基线）。

## 2. 已验证结论

### 2.1 IPC 协议栈（AOT 安全）
- **PipeTransport**：4 字节大端长度前缀帧，16MB 单帧上限，`ArrayPool` 复用缓冲，无反射、无运行时 JSON（AOT 兼容）。
- **WorkerProtocol**：`OverStream / SendAsync / ReceiveAsync / ReadBody / SendEnvelopeAsync` 统一封装帧读写。
- **IpcRouter**：`AcceptAsync / ConnectAsync / CallAsync / StreamAsync / BroadcastAsync / SetRequestHandler`，所有循环经 `BackgroundTaskRegistry.RunTrackedAsync` 登记，**无未登记 `Task.Run`**（满足 `FLY1003`）。
- 序列化走 `System.Text.Json` **源生成上下文**（`FlyEnvJsonContext`，已 `InternalsVisibleTo` 开放给测试），零运行时反射——这是 AOT 兼容的关键。

### 2.2 鉴权与握手
- `TokenIpcAuth(Func<string,bool>)`：一次性令牌握手。编排者生成 `_moduleHostToken` 写入 `helper.token`，并对 ModuleHost 连接做 `ProtocolHello{Version,Role,Token}` 校验，仅 `serverHello.Accepted` 后继续。
- 单实例锁 `Mutex("Global\\FlyEnv.Desktop")` 防重复核心进程。

### 2.3 执行隔离（S1 基线）
- 核心（Desktop）与 Worker（ModuleHost）、特权代理（Helper）**均为独立进程**，经 `SpawnTreeAsync` 拉起，天然进程边界。
- **特权永远经 Helper 白名单代理**：Helper 仅可在 `runPath` 内写入（`WriteHosts` / `WriteShimPath`），路径逸出 `runPath` 即 **fail-closed 拒绝**；令牌经常量时间比较（`CryptographicOperationsFixedEquals`）；退出码 3/4/5 区分无令牌/未授权/操作失败。
- 生命周期：`HeartbeatLoop`（PeriodicTimer 5s）+ `ReadLoop` 并发；收到 `Control("drain")` 即优雅退出；关闭走 `Broadcast(drain) → Drain → CancelAll → AwaitAll(5s) → Cancel server → ReleaseMutex`，确定性关机无孤儿。

### 2.4 背压（契约测试覆盖）
- `EventBus` 每类型一个 `BoundedChannel`（容量 4096，`DropOldest`）；发布方 `WriteAsync` 在满时立即返回，**永不被消费者背压阻塞**。
- 契约测试 `EventBusTests.DropOldest_...` 确定性验证：无消费者时发布 10000 事件不阻塞发布方，订阅后仅收到最近 4096 个（最旧丢弃）。
- `SnapshotCenter` CAS（`TryPublish` 乐观锁）由 `LayeredSnapshotTests` 与 `SnapshotCenterTests` 覆盖：版本冲突拒绝、不丢更新。

## 3. 与决策 D2 的偏差（需记录）

架构 D2 建议 IPC 用 **MessagePack 帧**；P0 改用 **System.Text.Json 源生成** 帧。理由：(1) JSON 源生成在 P0 即 AOT 安全，零额外依赖；(2) P0 无高吞吐热路径，JSON 可读性利于调试与契约测试。MessagePack 仍是热路径目标，但属 P1 优化项；**切换时不破坏协议版本协商**（帧格式与序列化层解耦）。此偏差不违反架构意图，仅推迟 D2 的选型落地。

## 4. 风险与回滚

- **风险**：`EventBus.Subscribe` 内部使用 `Task.Run` 拉起读取循环（属 `FLY1003` 关注点，但仅限订阅消费端，且异常被捕获记日志，不扩散到发布方）。后续若要求订阅循环也登记到 `BackgroundTaskRegistry`，可小改。
- **风险**：full IPC 握手/取消/超时/孤儿回收的端到端演练需编排者+Worker 同跑，P0 以契约测试覆盖协议原语，端到端演练留 P1（P0 退出条件 #2 的「崩溃/孤儿回收」联调）。
- **回滚**：协议层与序列化层解耦，JSON↔MessagePack 切换可逆；进程隔离为结构设计，无回滚负担。

## 5. 对 D2 / P0 退出条件 #2 的结论

IPC 握手、取消、超时、背压、CAS 已由契约测试证明；进程隔离（S1）由独立宿主+Helper 特权代理落地。端到端崩溃/孤儿回收联调在 P1 完成。D2 的 MessagePack 选型推迟但 reversible。
