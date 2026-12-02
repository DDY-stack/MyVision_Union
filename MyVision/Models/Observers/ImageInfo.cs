using HalconDotNet;
using System.Collections.Generic;

namespace MyVision.Models.Observers
{
    public class ImageInfo
    {
        public string key { get; set; }
        /// <summary>TCP 报文里的 code，按二维码保存时用作文件夹名。</summary>
        public string Code { get; set; }
        public int Style { get; set; }
        public HObject Image { get; set; }
        public ImageSource imageSource { get; set; }
        public Dictionary<ImageSource, object> parameters { get; set; } = new Dictionary<ImageSource, object>();
    }

    public enum ImageSource
    {
        TX1,//测量软件发送图片
        TX2,//测量软件发送接收分开
        Local = 3 // 本地加载图片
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
