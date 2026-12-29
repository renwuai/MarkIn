using MarkIn;
using System.Collections.Concurrent;
using System.IO.Pipes;

// 使用随机管道名，确保测试不会唤醒桌面上的真实实例。
var name = "MarkIn_Test_" + Guid.NewGuid().ToString("N");
var queue = new ConcurrentQueue<string[]>();
using var server = new SingleInstanceBridge(paths =>
{
    if (paths.Count == 3) return false;
    queue.Enqueue(paths.ToArray());
    return true;
}, name);
server.StartListening();

void Check(bool result, string scenario)
{
    if (!result) throw new InvalidOperationException(scenario);
    Console.WriteLine("通过 " + scenario);
}

bool Send(params string[] paths) => SingleInstanceBridge.SendToRunningInstance(paths, name);
var file = Path.GetFullPath("测试 文档.md");
Check(Send() && queue.TryDequeue(out var empty) && empty.Length == 0, "空请求可正常唤醒");
Check(Send(file, file + "2") && queue.TryDequeue(out var pair) && pair.SequenceEqual(new[] { file, file + "2" }), "多文件完整入队后确认");
Check(!Send(file, file, file) && queue.IsEmpty, "拒绝入队不报告成功");
Check(!Send("relative.md") && queue.IsEmpty, "相对路径不入队");
Check(!Send(file + new string('文', 24000)) && queue.IsEmpty, "超长路径不截断转发");
using (var broken = new NamedPipeClientStream(".", name, PipeDirection.InOut))
{
    broken.Connect(1500);
    broken.Write(BitConverter.GetBytes(100));
    broken.WriteByte(1);
}
Check(Send(file) && queue.TryDequeue(out var last) && last.Single() == file && queue.IsEmpty, "丢弃半包后仍能收发");
