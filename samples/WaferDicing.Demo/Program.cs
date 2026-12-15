using System;

namespace WaferDicing.Demo;

sealed class Program
{
    // 骨架階段（sdd/wafer-dicing-demo 任務 1）僅保留入口佔位；
    // Avalonia 殼層（App.axaml / MainWindow）與 Simulation 總裝配將於後續任務接上。
    [STAThread]
    public static void Main(string[] args)
    {
        // 尚無 UI 與模擬邏輯；保持最小可編譯入口。
    }
}
