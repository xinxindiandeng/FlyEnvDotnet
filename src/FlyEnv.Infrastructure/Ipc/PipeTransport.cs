using System.Buffers;
using System.Globalization;
using System.IO;
using FlyEnv.Core.Errors;

namespace FlyEnv.Infrastructure.Ipc;

/// <summary>
/// 管道传输（开发文档 I9 / X1 协议包）。
/// 在 Stream（命名管道/UDS）之上提供长度前缀帧（4 字节大端长度 + 负载），
/// 与具体协议无关——负载由上层（Ipc X1）序列化/反序列化。
/// 决策：有界帧上限防恶意超大帧；读取不足按连接关闭处理。
/// </summary>
public sealed class PipeTransport : IAsyncDisposable
{
    // 单帧上限 16MB（防内存耗尽攻击）。
    private const int MaxFrameBytes = 16 * 1024 * 1024;

    private readonly Stream _stream;
    private bool _disposed;

    private PipeTransport(Stream stream) => _stream = stream;

    /// <summary>基于已有流构造传输（命名管道/UDS 连接建立后调用）。</summary>
    /// <param name="stream">双向流。</param>
    /// <returns>传输实例。</returns>
    public static PipeTransport OverStream(Stream stream) => new(stream);

    /// <summary>
    /// 发送一帧（长度前缀 + 负载）。
    /// </summary>
    /// <param name="payload">负载字节。</param>
    /// <param name="ct">取消令牌。</param>
    public async Task SendFrameAsync(ReadOnlyMemory<byte> payload, CancellationToken ct)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (payload.Length > MaxFrameBytes)
            throw new InfrastructureException(new ErrorEnvelope
            {
                Code = new ErrorCode("infra.ipc.frameTooLarge"),
                Message = string.Format(CultureInfo.CurrentCulture, InfrastructureStrings.FrameTooLarge, MaxFrameBytes),
            });

        // 4 字节大端长度头。
        var header = new byte[4];
        header[0] = (byte)(payload.Length >> 24);
        header[1] = (byte)(payload.Length >> 16);
        header[2] = (byte)(payload.Length >> 8);
        header[3] = (byte)payload.Length;

        await _stream.WriteAsync(header, ct).ConfigureAwait(false);
        await _stream.WriteAsync(payload, ct).ConfigureAwait(false);
        await _stream.FlushAsync(ct).ConfigureAwait(false);
    }

    /// <summary>
    /// 接收一帧；连接关闭返回 null。
    /// </summary>
    /// <param name="ct">取消令牌。</param>
    /// <returns>负载字节；连接关闭为 null。</returns>
    public async Task<byte[]?> ReceiveFrameAsync(CancellationToken ct)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        var header = await ReadExactAsync(4, ct).ConfigureAwait(false);
        if (header is null)
            return null;

        int length = (header[0] << 24) | (header[1] << 16) | (header[2] << 8) | header[3];
        if (length < 0 || length > MaxFrameBytes)
            throw new InfrastructureException(new ErrorEnvelope
            {
                Code = new ErrorCode("infra.ipc.frameInvalid"),
                Message = string.Format(CultureInfo.CurrentCulture, InfrastructureStrings.FrameInvalid, length),
            });

        if (length == 0)
            return Array.Empty<byte>();

        return await ReadExactAsync(length, ct).ConfigureAwait(false);
    }

    // 读取精确 n 字节；流结束返回 null。
    private async Task<byte[]?> ReadExactAsync(int count, CancellationToken ct)
    {
        var buffer = ArrayPool<byte>.Shared.Rent(count);
        try
        {
            int total = 0;
            while (total < count)
            {
                int read = await _stream.ReadAsync(buffer.AsMemory(total, count - total), ct).ConfigureAwait(false);
                if (read == 0)
                {
                    // 连接关闭：若已读部分则视为异常，否则干净关闭。
                    if (total == 0)
                        return null;
                    throw new InfrastructureException(new ErrorEnvelope
                    {
                        Code = new ErrorCode("infra.ipc.streamClosed"),
                        Message = InfrastructureStrings.StreamClosedMidFrame,
                    });
                }

                total += read;
            }

            var result = new byte[count];
            Buffer.BlockCopy(buffer, 0, result, 0, count);
            return result;
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        if (_disposed)
            return;
        _disposed = true;
        await _stream.DisposeAsync().ConfigureAwait(false);
    }
}
