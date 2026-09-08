using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Security.RightsManagement;
using System.Text;

namespace MyVision.Models.GlobalPersonalized
{
    public class GlobalCYsteel
    {
        // 实例化 4 个工位
        private Workstation[] _workstations = new Workstation[]
        {
            new Workstation(),
            new Workstation(),
            new Workstation(),
            new Workstation()
        };

        // 收到二维码的入口
        public void HandleNewQrCode(int stationId, string qrCode)
        {
            _workstations[stationId - 1].ReceiveQrCode(qrCode);
        }

        // 收到数据的入口
        public string HandleNewImg(int stationId, int position)
        {
            return _workstations[stationId - 1].ReceiveData(position);
        }

        public void Reset()
        {
            _workstations= new Workstation[]
            {
                new Workstation(),
                new Workstation(),
                new Workstation(),
                new Workstation()
            };
        }
    }
    public class Workstation
    {

        // 使用双向链表代替队列，因为它支持从头遍历，也支持安全的中间删除
        private readonly LinkedList<CodeInfo> _qrCodeList = new LinkedList<CodeInfo>();
        private readonly object _lockObj = new object();

        /// <summary>
        /// 收到二维码，加入工位队列尾部
        /// </summary>
        public void ReceiveQrCode(string qrCode)
        {
            lock (_lockObj)
            {
                _qrCodeList.AddLast(new CodeInfo(qrCode));
            }
        }

        /// <summary>
        /// 收到数据，进行规则匹配
        /// </summary>
        public string ReceiveData(int position)
        {
            // 校验位置有效性
            if (position < 1 || position > 16) return "ERR";

            lock (_lockObj)
            {
                // 从最先进队列的第一个二维码开始往后找
                var currentNode = _qrCodeList.First;

                while (currentNode != null)
                {
                    var task = currentNode.Value;
                    if (task.TryFill(position))
                    {
                        // 判断该二维码是否 16 个位置都集齐了
                        if (task.IsComplete)
                        {
                            _qrCodeList.Remove(currentNode);
                        }
                        return task.Code;
                    }
                    currentNode = currentNode.Next;
                }
                return "ERR";
            }
        }
    }
    public class CodeInfo
    {
        public int Station { get; set; }//工位
        public string Code { get; set; }//二维码
        public bool[] ImgPosition { get; set; } = Enumerable.Repeat(false, 16).ToArray();//该二维码是否使用了某个位置
        private int _filledCount = 0;
        public CodeInfo(string qrCode)
        {
            Code = qrCode;
        }
        public bool TryFill(int position)
        {
            int index = position - 1; // 转为数组索引
            if (ImgPosition[index])
            {
                return false; // 该位置已经被使用了
            }

            ImgPosition[index] = true;
            _filledCount++;
            return true;
        }
        public bool IsComplete => _filledCount == 16;
    }
}
