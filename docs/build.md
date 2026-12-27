# 从源码构建

[返回首页](../README.md) · [配置指南](configuration.md)

项目使用 C#、WPF、.NET Framework 4.8 和 Windows x64。需要 .NET Framework 的 64 位 C# 编译器和 Windows PowerShell 或 PowerShell 7。新版 PowerShell 7 能正确读取 UTF-8 中文路径。默认构建无需 NuGet 和前端工具链。

在仓库根目录运行以下命令。输出目录需为空，脚本不会覆盖已有程序。

```powershell
& .\src\Build.ps1 -Destination .\dist
& .\src\reslab\BuildLab.ps1 -Destination .\RES-Lab
```

主程序为 `dist/DeckTime8.exe`。生成器和两段视频需在同一个文件夹。按 [本机示例](../RES-Lab/README.md) 生成适配当前路径的工程。自编译程序的文件摘要受编译器和构建标识影响，未必与预编译下载相同。

## 检查程序

```powershell
$report = Join-Path $PWD ('check-' + [guid]::NewGuid().ToString('N') + '.txt')
Start-Process -FilePath .\dist\DeckTime8.exe -ArgumentList @('--check', ('"' + $report + '"')) -WindowStyle Hidden -Wait
Get-Content -LiteralPath $report -Encoding utf8
```

也可以在软件中点「诊断 → 离线自检」。命令行模式只验证本机临时端口和离线数据，不连接外置声卡、MIDI 或 Resolume。

## 基础回归

```powershell
& .\test\Verify.ps1 -Seconds 120
```

检查合成状态包、模拟介质、时间码编码、OSC 收发与八路回环，生成新的测试目录。若安装 Node.js，会附加运行独立的 OSC 收发验证。可选的 `test/decode.py` 用 Python 3 和 NumPy 从测试目录中的 Signals 子目录解码。**测试 WAV 包含 LTC，不能当作音乐播放。**

## 目录

| 路径 | 内容 |
| --- | --- |
| `src/` | 程序、WPF 资源、系统接口与构建入口 |
| `src/reslab/` | 无声示例工程生成器及模板 |
| `test/` | 可独立运行的基础回归 |
| `presets/` | 五个示例配置和一份模拟歌曲库 |
| `docs/` | 接线、OSC 控制和示例截图 |
| `RES-Lab/` | A-Sky、B-Coast 和联调说明 |

## 提交前

保留自己的 `.dt8`、`.dt8lib`、`.avc`、设备数据库、音乐和演出日志于仓库之外。不要提交本机驱动标识、私有地址、密钥或原始网络抓包。仓库中的示例使用模拟机位、本机回环和文档示例地址。

