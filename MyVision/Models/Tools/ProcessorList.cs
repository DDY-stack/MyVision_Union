using OnnxLibary;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;

namespace MyVision.Models.Tools
{
    public sealed class ProcessorOption
    {
        public string Name { get; init; } = "";
        public int Value { get; init; }
    }

    public static class ProcessorList
    {
        public static void Fill(ObservableCollection<ProcessorOption> processors)
        {
            processors.Clear();
            foreach (var item in Build())
                processors.Add(item);
        }

        static List<ProcessorOption> Build()
        {
            var list = new List<ProcessorOption> { new() { Name = "CPU", Value = 0 } };
            var adapters = DmlAdapters.ListHardware();
            foreach (var adapter in adapters)
            {
                bool dup = adapters.Count(a => a.Name == adapter.Name) > 1;
                string name = dup ? $"{adapter.Name} (设备{adapter.DeviceId})" : adapter.Name;
                list.Add(new ProcessorOption { Name = name, Value = adapter.DeviceId + 1 });
            }
            return list;
        }
    }
}
