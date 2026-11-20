# 模板缺失 / 多出检查

在安装 HALCON x64 运行时并配置其 native DLL 路径的机器上运行：

```powershell
dotnet run --project tests/TemplateDefectChecks/TemplateDefectChecks.csproj
```

合成亮、暗字符图像验证实际区域提取、逐块面积筛选、边缘容差、光照变化、局部搜索范围、宽笔画补全、完全与多数缺失，以及减少域和输入对象不被修改。

另通过 `TemplateMatchingInfo` 的检测入口验证新参数接入、旧固定灰度不再影响结果、新参数默认值与旧 JSON 配置兼容。模板匹配姿态固定为恒等变换，不依赖随机匹配分数或设备连接。
