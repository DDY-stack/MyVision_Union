# 开放轮廓建模检查

在安装 HALCON x64 运行时并具备有效许可的 Windows 机器上执行：

```powershell
$env:PATH = "$env:HALCONROOT/bin/$env:HALCONARCH;$env:PATH"
dotnet run --project tests/OpenContourModelChecks/OpenContourModelChecks.csproj
```

用合成图像验证区域边界转轮廓、擦除后开放轮廓建模、原图与平移图匹配、保存与重新加载亚像素轮廓、切换普通轮廓模板和 NCC 模板时清理状态。验证规范 `.xld.hobj` 文件和旧 `.xld` 文件均可加载，保留全部顶点和断口，坐标存储误差不超过 `1e-5` 像素。另验证编辑器保留源轮廓亚像素坐标、全部擦空后仍保留轮廓编辑模式，以及重新设置轮廓后恢复正确状态。

测试使用唯一的系统临时目录保存模型和全部附属文件，结束时清理，不读写用户项目模板。不创建窗口或显示确认弹窗。
