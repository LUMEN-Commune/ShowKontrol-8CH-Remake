# ShowKontrol 复刻 · 8 通道版

**DeckTime 8　|　v1.3.0**　·　**[下载 Windows x64 运行包](https://github.com/LUMEN-Commune/ShowKontrol-8CH-Remake/releases/download/v1.3.0/DeckTime8-v1.3.0-Windows-x64.zip)**　·　[软件画面](#软件画面)　·　[配置指南](docs/configuration.md)　·　[版本说明](https://github.com/LUMEN-Commune/ShowKontrol-8CH-Remake/releases/tag/v1.3.0)

[![八路监看，四台 A 组与四台 B 组同时显示标题、播放位置、波形和 BPM](docs/images/01-monitor.png)](docs/images/01-monitor.png)

**八路监看主界面**　A1–A4 与 B1–B4 同时读取。画面中可直接查看歌名、时码、波形、BPM、播放状态与选中机位。点击截图可看原图。

**DeckTime 8** 是一款用于 DJ 演出、灯光和视频联动的 Windows 工具。它能同时监看 8 台碟机，跟随选中的一路送出时间码，也能让八路分别输出。把素材切换标在歌曲波形上，换机位后，只要完整歌名和曲长一致，就会自动匹配这首歌的触发库。

> 独立开发的非官方实现，参考 ShowKontrol 的演出工作流程。使用自己的程序和示例素材，不包含 ShowKontrol、先锋或 Resolume 的安装程序、授权文件或音乐。

## 软件画面

### 八路监看 → 模拟换歌 → 波形打点

[![11.5 秒演示，八路时码前进、A1 切到天空之下、波形播放头经过第 3 秒与第 6.5 秒](docs/images/09-demo.gif)](docs/images/09-demo.gif)

[播放原始动图](docs/images/09-demo.gif)　·　[波形打点高清图](docs/images/02-waveform.png)　·　[Resolume 联调效果](docs/images/08-live.png)　·　[浏览所有截图](docs/images/)

| 歌曲触发库 | Resolume 字幕与素材 |
| --- | --- |
| [![同名同曲长自动匹配歌曲库](docs/images/03-library.png)](docs/images/03-library.png) | [![中文歌名和文字特效](docs/images/07-resolume.png)](docs/images/07-resolume.png) |
| **双网卡信号接入** | **八路时码输出** |
| [![选择两组输入](docs/images/04-inputs.png)](docs/images/04-inputs.png) | [![八路路由](docs/images/05-timecode.png)](docs/images/05-timecode.png) |
| **双向 OSC 规则** | **波形上的多个时间点** |
| [![发送规则、歌名匹配与参数](docs/images/06-osc.png)](docs/images/06-osc.png) | [![同刻多条触发](docs/images/02-waveform.png)](docs/images/02-waveform.png) |

[安装与接线](docs/configuration.md)　·　[OSC 指令](docs/osc.md)　·　[无声演示工程](RES-Lab/README.md)　·　[编译源码](docs/build.md)

## 解压后先试一次换歌

Windows 10 / 11 x64，需 .NET Framework 4.8。下载上面的运行包，完整解压后双击 `DeckTime8.exe`。默认进入八路离线演示，无需连接碟机。按数字键 1–8 切换监看，再点「模拟换歌」。

如果已经安装 Resolume Arena，可以用随包的两段无声素材测试。

1. 在 `RES-Lab` 双击 `生成本机工程.exe`，用 Arena 打开生成的 `DT8-OSC-Test.avc`。打开 OSC Input，端口 7000，点亮底层 **OSC TITLE**。
2. 在 DeckTime 载入 [05 配置](presets/05-RES-波形触发库.dt8)，再到「触发库 → 打开库」载入 [05 演示库](presets/05-波形联调.dt8lib)。
3. 在「监看」选 A1，进入「OSC / RES」核对目标，在右上角开启 OSC。回到「监看」，点击「模拟换歌」进入《天空之下》。等 7 秒再换一次。

| 进度 | 字幕 | 第 2 层素材 |
| --- | --- | --- |
| 开始播放 | 天空之下 | 第 1 列，青色天空 |
| 3.000 秒 | 天空之下 | 第 2 列，紫红海岸，同时刷新字幕 |
| 6.500 秒 | 天空之下 | 返回第 1 列 |
| 换歌后 | 霓虹海岸 | 第 2 列 |

[查看八张联调截图](docs/images/08-live.png) · [仅按歌名切换的 03 预设](presets/03-RES-按歌切素材.dt8)

## 在波形上写动作

在「波形打点」双击加点，或在播放位置可信时按 **M**。选「RES · 触发素材」，填 **图层 2、素材列 2**，程序就会生成 `/composition/layers/2/clips/2/connect` 和 `i:1`。

![同一个 3 秒位置安排切素材和刷新歌名，右侧只填写层号与素材列](docs/images/02-waveform.png)

- 同一时刻可以复制多条指令，拖动标记调整时间。点「应用修改」，再按 **Ctrl+S** 保存歌曲库。
- 在「触发库」选择关闭、选中一路或全部八路。这个范围和时码送出、自动字幕互相独立。
- 0 毫秒用于首次播放。普通标记在位置可信且连续向前经过时执行。回跳时是否重新触发可按点设置。

## 接入和输出

| 功能 | 支持范围 |
| --- | --- |
| 先锋碟机 | CDJ-2000NXS、CDJ-2000NXS2、CDJ-3000 |
| 双组输入 | PRO DJ LINK 直连、只监听、TCNet。混合机型推荐 4 + 4，适配机型可用 5 + 3 或 6 + 2 |
| 时间码 | ArtTimeCode、LTC 音频、MIDI Time Code、TCNet TIME |
| 帧率 | 24、25、29.97 DF、30 fps |
| 歌名与波形 | 简体、繁体、中英混排。支持本地音频、传统设备库和分析文件 |
| OSC | 双向收发、自定义参数、事件映射、字幕转发和按层触发素材 |

## 验证和使用边界

1.3.0 已用模拟碟机在 Resolume Arena 7.23.2 上验证中文标题、换歌切素材和波形多点触发。另做了八路 ArtTimeCode 回环、独立 LTC 与 MTC 解码、公开碟机报文回放。实际八台碟机、现场交换机、声卡和 MIDI 端口请在演出前单独联排。

> **LTC 是时间码信号。** 只能接专用线路，不能送进耳机或扩声总线。首次测试请断开舞台输出。主窗口按 **Esc** 请求停止 OSC 和时码，并在接收端确认停止。

预编译文件没有商业代码签名。下载后可对照 [SHA-256](https://github.com/LUMEN-Commune/ShowKontrol-8CH-Remake/releases/download/v1.3.0/SHA256SUMS.txt)。选择 GitHub 的 Code → Download ZIP 会下载仓库快照，直接运行请用本页顶部的 Windows 包。

<img src="docs/images/decktime.svg" alt="DeckTime 8" width="100%">
