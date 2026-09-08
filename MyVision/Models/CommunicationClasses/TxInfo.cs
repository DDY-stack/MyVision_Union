using MyVision;
using Newtonsoft.Json;
using System;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Threading.Tasks;


namespace MyVision.Models.CommunicationClasses
{
    public class TxTcpInfo<T>
    {
        public bool success { get; set; }
        public string message { get; set; }
        public string errCode { get; set; }
        public T result { get; set; }
        public long timestamp
        {
            get
            {
                return DateTimeOffset.Now.ToUnixTimeSeconds();
            }
        }


        /// <summary>
        /// 消耗时间（ms）
        /// </summary>
        public int costTime { get; set; }


        public override string ToString()
        {
            string str = JsonConvert.SerializeObject(this, App.options);
            return str;
        }
    }

    /// <summary>
    /// 按 id 的结果队列（线程安全，FIFO：先入先取）。
    /// style=70 可等待 style=27 推理完成后再取走队首结果。
    /// </summary>
    public class TxTCPQueueManager
    {
        private readonly ConcurrentDictionary<string, ConcurrentQueue<int>> _queues =
            new ConcurrentDictionary<string, ConcurrentQueue<int>>();

        /// <summary>
        /// 向指定 id 的队列尾部追加结果
        /// </summary>
        public void Enqueue(string id, int value)
        {
            var queue = _queues.GetOrAdd(id, _ => new ConcurrentQueue<int>());
            queue.Enqueue(value);
        }

        /// <summary>
        /// 取出队首结果；队列为空时 result=2
        /// </summary>
        public bool TryDequeue(string key, out int result)
        {
            if (_queues.TryGetValue(key, out var queue) && queue.TryDequeue(out result))
                return true;

            result = 2;
            return false;
        }

        /// <summary>
        /// 取出队首结果；尚未就绪则等待，超时返回 2
        /// </summary>
        public async Task<int> DequeueAsync(string key, TimeSpan timeout)
        {
            var sw = Stopwatch.StartNew();
            while (sw.Elapsed < timeout)
            {
                if (TryDequeue(key, out var result))
                    return result;
                await Task.Delay(10).ConfigureAwait(false);
            }
            return 2;
        }
    }
}
