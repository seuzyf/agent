# VisionAiCopilot v5.1

独立的 Windows x64 WPF 视觉配参助手。支持 Vertex AI Gemini Express、OpenAI Chat Completions、OpenAI Responses 和 Ollama 原生协议。软件使用本机 HTTP 与 CcdVisionStudio 1.1 通信。运行方式见 [启动说明](启动说明.txt)。

## 光照诊断

在 CCD 设置里启用本机 HTTP，助手通过 `GET /api/snapshot` 读取固定画面。若另行开启「允许本机助手抓拍」，还可通过 `POST /api/lighting-frame` 获取一张新图。取图失败时清空预览并暂停发送。跟随 Mark 的 ROI 必须定位成功才能发送局部图，定位失败时仍可选择整图。两种方式均由 CCD 提供原图和可用的相机参数。助手不独占设备。

## 构建和测试

安装 .NET 8 SDK，在本目录执行 `./publish_win64.sh` 或 `./publish_win64.ps1`，发布至 dist/VisionAiCopilot。建议使用新的输出目录。

`dotnet run --project tests/VisionAiCopilot.Core.Tests -c Release` 运行独立测试。与 cdd 目录同级时，测试项目额外加载 cdd/Core 和 cdd/Examples，在真实本机 HTTP 服务中验证配套流程。软件本身无需 cdd 源码。

同级提供 cdd 且已解压 PCB 样本包时，运行 `dotnet run --project tests/VisionAiCopilot.Core.Tests -c Release -- --lighting dist/PCB` 可重新生成 Recipes 和 measurements.csv，覆盖同名测试输出。默认只在本地计算。明确追加 `--live-gemini` 才会使用环境变量 GEMINI_EXPRESS_API_KEY 将 Lighting 下的 ROI 图逐张发送到 Vertex AI，调用可能计费，回复写入相应的 .advice.json。

## 接口与限制

Gemini Express 只使用固定的 Vertex AI 域名、x-goog-api-key、generateContent、thinkingLevel 和 PNG inlineData。模型列表按用户提供的名称配置。OpenAI 和 Ollama 可自定义地址，模型必须支持图片并能按要求输出 JSON。不同协议的凭据隔离。v4 原明文键不会被自动发送或复用。请重新输入并保存。

单图会按主程序返回的 Mark 变换采样。批测不返回每张图的变换矩阵，叠加图按基准 ROI 外扩 10% 裁剪。偏移较大时请切回单图复核。取消不会撤销已下发的配置。局部亮度提示是启发式的，不等价于检测结论。
