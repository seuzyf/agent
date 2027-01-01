# CCD 视觉检测与 AI 配参助手

Windows 10/11 x64 绿色版。下载所需 ZIP，分别完整解压到新目录，运行同名 EXE。两个程序均包含 .NET 8 运行时，未做数字签名。

| 应用 | Windows 下载 | 源码与说明 |
| --- | --- | --- |
| CcdVisionStudio 1.1.0 | [CCD 检测软件](https://github.com/seuzyf/agent/releases/download/v1.1.0/CcdVisionStudio-win-x64.zip) | [cdd](cdd/) |
| VisionAiCopilot 5.1.0 | [AI 配参助手](https://github.com/seuzyf/agent/releases/download/v1.1.0/VisionAiCopilot-win-x64.zip) | [agent](agent/) |

[发布页与校验值](https://github.com/seuzyf/agent/releases/tag/v1.1.0)

## 单独使用 CCD

只运行 CcdVisionStudio.exe 即可导入图片、连接相机、画框、配参和检测。无需安装助手、启用 HTTP 或配置模型。随附 Examples 可用于[离线验收](cdd/README.md)。

## 配套使用

1. 在 CCD「设置」勾选「启用本机 HTTP 对接」，需要抓拍时再勾选「允许本机助手抓拍」，点「应用」。服务只监听本机，默认端口 18080，每次重启后默认关闭。仅在可信电脑开启，本机其他进程也可访问。
2. 在同一台电脑启动助手。核对「设置 → CCD 与窗口」端口。在 CCD 导入图片或拍照，选好检测框后，在助手点「读取左侧画面」。取图无需 API Key。
3. 打开助手「光照诊断」。点「读取固定画面」获取 CCD 当前静态原图，或点「相机抓一帧」让 CCD 从相机流抓取单帧。可在 CCD「相机调参」预览期间反复抓拍，对比调整前后画面。抓拍不替换编程图、不入库、不触发检测。
4. 选择整图或检测框，先看本地亮度统计。配置好支持图片的模型后，点「分析光照」才会向模型发送所选画面。整图需要再次确认。助手提供建议，曝光、增益和灯光由操作者调整。

助手支持 Gemini Express、OpenAI Chat Completions、OpenAI Responses 和 Ollama。接入本地模型和密钥管理见[助手启动说明](agent/启动说明.txt)。使用云端模型前请确认工位图像允许外发。
