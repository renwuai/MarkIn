using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace MarkIn;

/// <summary>
/// 单实例命名管道通信桥：按当前用户与会话隔离命名，限制消息大小与超时，安全回收后台任务。
/// </summary>
internal sealed class SingleInstanceBridge : IDisposable
{
    private const int MaxPayloadBytes = 64 * 1024;

    [DllImport("user32.dll")]
    private static extern bool AllowSetForegroundWindow(int dwProcessId);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetNamedPipeServerProcessId(Microsoft.Win32.SafeHandles.SafePipeHandle pipe, out int serverProcessId);

    private static readonly string PipeName = BuildScopedPipeName();
    internal static string MutexName => @"Local\" + PipeName + "_Mutex";

    private readonly string _pipeName;
    private readonly CancellationTokenSource _cts = new();
    private readonly Func<IReadOnlyList<string>, bool> _onFilesReceived;
    private Task? _listenTask;

    public SingleInstanceBridge(Func<IReadOnlyList<string>, bool> onFilesReceived, string? pipeName = null)
    {
        _pipeName = pipeName ?? PipeName;
        _onFilesReceived = onFilesReceived;
    }

    private static string BuildScopedPipeName()
    {
        var sessionId = Process.GetCurrentProcess().SessionId;
        using var identity = System.Security.Principal.WindowsIdentity.GetCurrent();
        var userKey = identity.User!.Value;
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(userKey)))[..12];
        return $"MarkIn_IpcPipe_v2_{sessionId}_{hash}";
    }

    public void StartListening()
    {
        _listenTask = Task.Run(ListenLoopAsync);
    }

    public static bool SendToRunningInstance(IReadOnlyList<string> filePaths, string? pipeName = null)
    {
        var data = Encoding.UTF8.GetBytes(string.Join('\n', filePaths));
        if (data.Length > MaxPayloadBytes) return false;
        for (var attempt = 0; attempt < 3; attempt++)
        {
            try
            {
                using var client = new NamedPipeClientStream(".", pipeName ?? PipeName, PipeDirection.InOut,
                    PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                client.Connect(timeout: 800);
                if (GetNamedPipeServerProcessId(client.SafePipeHandle, out var pid))
                    _ = AllowSetForegroundWindow(pid);
                using var timeout = new CancellationTokenSource(2000);
                client.WriteAsync(BitConverter.GetBytes(data.Length), timeout.Token).AsTask().GetAwaiter().GetResult();
                client.WriteAsync(data, timeout.Token).AsTask().GetAwaiter().GetResult();
                var ack = new byte[1];
                client.ReadExactlyAsync(ack, timeout.Token).AsTask().GetAwaiter().GetResult();
                return ack[0] == 1;
            }
            catch (Exception ex) when (ex is IOException or TimeoutException or OperationCanceledException or UnauthorizedAccessException)
            {
                if (attempt < 2) Thread.Sleep(150);
            }
        }
        return false;
    }

    private async Task ListenLoopAsync()
    {
        var token = _cts.Token;
        while (!token.IsCancellationRequested)
        {
            try
            {
                using var server = new NamedPipeServerStream(
                    _pipeName,
                    PipeDirection.InOut,
                    maxNumberOfServerInstances: 4,
                    PipeTransmissionMode.Byte,
                    PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);

                await server.WaitForConnectionAsync(token).ConfigureAwait(false);

                using var readCts = CancellationTokenSource.CreateLinkedTokenSource(token);
                readCts.CancelAfter(2000);

                // 长度前缀使双方不必依赖关闭连接来判断消息边界，截断或超长请求不入队。
                var header = new byte[4];
                await server.ReadExactlyAsync(header, readCts.Token).ConfigureAwait(false);
                int length = BitConverter.ToInt32(header);
                if (length < 0 || length > MaxPayloadBytes) continue;
                var bytes = new byte[length];
                await server.ReadExactlyAsync(bytes, readCts.Token).ConfigureAwait(false);
                var paths = new UTF8Encoding(false, true).GetString(bytes)
                    .Split('\n', StringSplitOptions.RemoveEmptyEntries);
                var accepted = Array.TrueForAll(paths, Path.IsPathFullyQualified) && _onFilesReceived(paths);
                await server.WriteAsync(new byte[] { accepted ? (byte)1 : (byte)0 }, readCts.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                break;
            }
            catch
            {
                try
                {
                    await Task.Delay(120, token).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
            }
        }
    }

    public void Dispose()
    {
        try
        {
            _cts.Cancel();
            _listenTask?.Wait(millisecondsTimeout: 600);
        }
        catch
        {
            // 忽略退出时的取消异常
        }
        finally
        {
            _cts.Dispose();
        }
    }
}
