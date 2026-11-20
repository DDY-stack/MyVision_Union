using HalconDotNet;
using System;
using System.Collections.Generic;
using System.Text;

namespace MyVision.Models.Observers
{
    public class ImageInfo
    {
        public string key { get; set; }
        /// <summary>TCP 报文里的 code，按二维码保存时用作文件夹名。</summary>
        public string Code { get; set; }
        public int Style { get; set; }
        public string AiModel { get; set; }
        public List<PosePointDto> PosePoints { get; set; }
        public HObject Image { get; set; }
        public ImageSource imageSource { get; set; }
        /// <summary>本次 BN 触发的区域结果和完成信号协调器，仅在运行期间使用。</summary>
        [System.Text.Json.Serialization.JsonIgnore]
        public BnModbusCycle BnCycle { get; set; }
        public Dictionary<ImageSource, object> parameters { get; set; } = new Dictionary<ImageSource, object>();
    }

    public class PosePointDto
    {
        public float x { get; set; }
        public float y { get; set; }
    }

    public enum ImageSource
    {
        TX1,//测量软件发送图片
        TX2,//测量软件发送接收分开
        Camera,//相机采图
        Local,//本地加载图片
        Modbus//Modbus 触发
    }

    public class ImageObservable : IImageObservable
    {
        private List<IImageObserver> observers = new List<IImageObserver>();

        public void Add(IImageObserver observer)
        {
            observers.Add(observer);
        }

        public void Notify(ImageInfo info)
        {
            foreach (var observer in observers)
            {
                observer.Update(info);
            }
        }

        public void Remove(IImageObserver observer)
        {
            observers.Remove(observer);
        }
    }

    public interface IImageObservable
    {
        void Add(IImageObserver observer);

        void Remove(IImageObserver observer);

        void Notify(ImageInfo image);
    }

    public interface IImageObserver
    {
        void Update(ImageInfo image);
    }
}
