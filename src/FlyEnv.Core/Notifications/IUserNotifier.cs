namespace FlyEnv.Core.Notifications;

/// <summary>
/// 本地通知通道（安装完成 / 安装失败 / 服务异常等「要让人看见」的结果）。
///
/// 契约：
/// ① <b>不抛业务异常</b>——通知是旁路，通知失败绝不能让主流程（安装/启动）失败；
/// ② 实现须**同时**广播 <c>UserNotified</c> 事件（UI 用）与落盘（跨重启可查）；
/// ③ 幂等友好：同一 <see cref="UserNotification.Key"/> 重复提交是允许的，
///    去重由消费方决定（UI 可以合并，落盘保留全部，便于事后核对时间线）。
/// </summary>
public interface IUserNotifier
{
    /// <summary>
    /// 发送一条通知。
    /// </summary>
    /// <param name="notification">通知内容。</param>
    /// <param name="ct">取消令牌。</param>
    /// <returns>异步任务（实现内部吞掉所有异常，不向上抛）。</returns>
    Task NotifyAsync(UserNotification notification, CancellationToken ct);
}
