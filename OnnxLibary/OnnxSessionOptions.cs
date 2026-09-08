using Microsoft.ML.OnnxRuntime;

namespace OnnxLibary
{
    public static class OnnxSessionOptions
    {
        /// <summary>
        /// Processor：0=CPU，其余为 DirectML 设备号 + 1（与 DXGI EnumAdapters1 一致）。
        /// </summary>
        public static SessionOptions Create(int processor, int intraOpNumThreads, bool tensorRt = false)
        {
            var options = new SessionOptions();
            options.GraphOptimizationLevel = GraphOptimizationLevel.ORT_ENABLE_ALL;
            options.IntraOpNumThreads = intraOpNumThreads + 1;
            if (processor == 0)
            {
                options.AppendExecutionProvider_CPU();
                options.EnableMemoryPattern = true;
                return options;
            }

            if (tensorRt)
            {
                options.AppendExecutionProvider_Tensorrt(processor - 1);
                options.EnableMemoryPattern = true;
                return options;
            }

            options.EnableMemoryPattern = false;
            options.EnableCpuMemArena = false;
            options.ExecutionMode = ExecutionMode.ORT_SEQUENTIAL;
            options.AppendExecutionProvider_DML(processor - 1);
            return options;
        }
    }
}
