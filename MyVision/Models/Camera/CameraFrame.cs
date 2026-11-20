using HalconDotNet;
using System.Collections.Generic;

namespace MyVision.Models.Camera
{
    public class CameraFrame
    {
        public string SerialNumber { get; set; }
        public HObject Image { get; set; }
    }

    public interface ICameraObserver
    {
        void Update(CameraFrame frame);
    }

    public interface ICameraObservable
    {
        void Add(ICameraObserver observer);
        void Remove(ICameraObserver observer);
        void Notify(CameraFrame frame);
    }

    public class CameraObservable : ICameraObservable
    {
        readonly List<ICameraObserver> observers = new();

        public void Add(ICameraObserver observer)
        {
            if (observer != null && !observers.Contains(observer))
                observers.Add(observer);
        }

        public void Remove(ICameraObserver observer)
        {
            observers.Remove(observer);
        }

        public void Notify(CameraFrame frame)
        {
            foreach (var observer in observers)
                observer.Update(frame);
        }
    }
}
