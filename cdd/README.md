# CcdVisionStudio 1.1

适用于 Windows 10/11 x64 桌面。解压整个 CcdVisionStudio 目录，双击 CcdVisionStudio.exe。程序包含 .NET 8 桌面运行时。保留同目录 DLL 及子目录。Windows N 等精简系统需要安装媒体功能包，UVC 设备需要启用桌面应用相机权限。程序未作数字签名。

## 三步离线验收

1. 点「导入离线图片」，多选四张 Examples 目录下的 PNG。
2. 点「导入 Config」，选 Examples/program.json。该程序已内嵌两个 Mark 基准模板和两个 ROI。不要再在偏移图上重画 Mark。
3. 点「测试所有 FOV」。在汇总中双击异常行，再点击明细里的检出记录。

| 合成样本 | 预期 |
|---|---|
| 01_OK.png | 两框 OK，ROI 2 测得约 54 px |
| 02_OK_rotated.png | 旋转约 2°，双 Mark 补正后 OK |
| 03_NG_blob.png | ROI 1 检出亮点，ROI 2 仍然 OK |
| 04_NG_mark.png | 首个基准被遮挡，Mark 失配，整体 NG |

选中 ROI 1，测试选中框后点右上角查看预处理图。Examples/roi_config.json 是单框配置示例，只更新现有 ROI 1 的参数并重测，不能代替完整程序。

## 编程与取图

- 同一程序共用一套基准坐标、Mark、ROI 和参考图。图库中每个 FOV 是待测样本。建议所有样本使用相同工位、分辨率和标定。不同工位另存程序。导入图片只加入当前会话。「存为样本」在 %LOCALAPPDATA%\CcdVisionStudio\Samples 下保存无框 PNG，启动时重新加载。
- 选择一张正常基准图。「添加 Mark」后拖出直角框，选择纹理独特且稳定的区域。单点补偿平移，双点补偿平移和旋转。两个 Mark 要分开且易于区分。匹配在各自的外扩区域内进行，大角度、尺度变化或重复纹理可能导致失配或误匹配。移动或缩放 Mark 会用当前原图重新截取基准。
- 「添加检测框」后拖出 ROI，初始为白目标阈值连通域。点框选中，拖动框体平移，拖右下角改尺寸，方向键每次微调 1 px，Delete 删除，Esc 退出画框。滚轮以指针为中心缩放，空白处左拖或按住右键拖动画布。点「适应」复位。
- 左栏箭头切换框。点算子标题折叠，箭头调整顺序，叉号删除。输入数值后按 Enter 或移出焦点。参考图按 ROI 和算子类型保存，同类算子共用参考。NCC、形状和金板需要先在基准图上设定参考。改变 ROI 尺寸后需重设参考。用「保存程序」保存包含参考图的 JSON。原始样本单独保存。
- 「测试选中框」只输出局部结论。「测试当前 FOV」跑当前静态图的全部框。「测试所有 FOV」遍历图库并保留当前工作帧。所有测试均不启动相机。
- 「设置」中选择从 0 开始的设备编号。「相机调参」弹窗独占实时预览，属性按驱动的读写反馈启用，数值和自动曝光行为取决于驱动。拍照只取帧。F5 或「触发检测」会连接设备，连续 Grab 四次后 Retrieve 一次，检测并定格。依次尝试 DSHOW、MSMF、ANY。该策略减少旧帧，无法保证任意驱动的缓存深度或硬件触发时延。相机失败时请查看错误提示，画布保留原图并清空旧结论。
- 图像以常规 8 位 BGR 处理，PNG 无损保存解码后的帧。高位深、透明通道与相机原始 Bayer 数据不会保留。全图原点在左上，像素坐标向右、向下为正。检测明细坐标相对补正后的 ROI 左上角。双点变换使用原点旋转后平移，正角度在屏幕上为顺时针。

## 判定约定

预处理依次执行高斯、中值、顶帽或黑帽、CLAHE、Gamma 与增益中已添加的步骤。各检测算子读取同一处理结果。AND 要求全部通过，OR 要求至少一项通过。配置、模板、裁剪或执行错误强制 NG。未设 Mark 时按原坐标。启用 Mark 后失配会使整张图 NG，无 ROI 或无检测算子也不会判为合格。

| 算子 | OK 条件或指标 |
|---|---|
| bw_threshold_blob | 未发现满足面积及长宽比的连通域。白目标为灰度区间内，黑目标为其补集 |
| bridge_span_detect | 无亮连通域同时达到跨距比例与平均桥宽，平均宽度为面积除以轴向跨度 |
| gray_stats_presence | 灰度区间内像素占比在指定范围内 |
| hsv_color_extract | HSV 命中率达到下限 |
| ncc_template_match | 在 ROI 内使用反射补边，按 1° 搜索模板旋转和整数位移，归一化相关分达到下限 |
| shape_edge_match | Canny 边缘图在指定旋转范围的相关分达到下限 |
| edge_caliper_1d | 垂直于扫描方向取均值，找到满足极性与对比阈值的首个边缘 |
| line_pair_width | 首对反向边缘间距在宽度区间内 |
| circle_arc_fit | 轮廓椭圆拟合的平均半径在范围内，轴比和径向残差确定的圆度达到下限 |
| projection_profile | 灰度均值投影的完整上升再下降峰数等于预期 |
| local_dyn_threshold | 无达到面积下限的局部差异。正偏移检查亮点，负偏移检查暗点 |
| texture_gradient_energy | Sobel 梯度幅值均值在区间内 |
| golden_absdiff | 逐像素取 BGR 最大通道差，无超阈值且达到面积下限的连通域 |

## 本机 HTTP

每次启动默认关闭。设置勾选并应用后，仅监听 127.0.0.1，默认端口 18080。没有认证，仅在可信单机上短时启用，本机其他进程可读取图像和修改算法。无外部模型或云端调用。若 Windows 拒绝绑定，请检查端口占用及该用户的 HTTP.sys URL 保留权限。不要放开外部监听。

CCD 可独立运行，无需助手或模型。若配套使用 [VisionAiCopilot](../agent/)，可按需开放以下取图方式。

- `GET /api/snapshot` 返回当前固定原图。没有检测结果时也会计算 mark_result 供助手定位。
- 另行勾选「允许本机助手抓拍」并应用后，`POST /api/lighting-frame`（JSON 空对象）从当前设备取一帧，返回与 snapshot 同格式的原图、相机参数及定位结果。无需事先载入图片。抓拍帧仅供诊断，不覆盖当前画面、上次检测和图库。取图失败会返回错误。开启后，本机其他程序也能请求相机帧。
- 「相机调参」预览期间仍可查询健康状态、读取固定画面和抓拍。请关闭预览再下发算法或批测。助手在「分析光照」时才发送诊断图给配置的模型。

以下 PowerShell 示例在离线验收步骤后于解压目录执行。

```powershell
$base = 'http://127.0.0.1:18080/api'
Invoke-RestMethod "$base/health"
$s = Invoke-RestMethod "$base/snapshot"
$cfg = Get-Content ./Examples/roi_config.json -Encoding UTF8 -Raw
$type = 'application/json; charset=utf-8'
Invoke-RestMethod "$base/apply-config" -Method Post -ContentType $type -Body ([Text.Encoding]::UTF8.GetBytes($cfg)) | Select-Object ok,roi_id
$body = @{roi_config=($cfg | ConvertFrom-Json); image_ids=@($s.sample_library.image_id)} | ConvertTo-Json -Depth 20
$r = Invoke-RestMethod "$base/run-batch" -Method Post -ContentType $type -Body ([Text.Encoding]::UTF8.GetBytes($body))
$r.batch_results | Select-Object image_name,is_ok,mark_matched
```

图像字段是无前缀的 PNG Base64。配置需按 Examples/roi_config.json 提供完整参数。非法配置返回 400。批测按传入 ID 顺序返回指定 ROI 的判定，完成后刷新当前画布。ID 仅在当前会话有效。未取图时 snapshot 返回 400。请求体上限 1 MiB。检测与本机命令同步执行，大图、宽角度搜索和长批次可能占用界面和大量内存，请分批处理。

## 构建和验证

安装 .NET 8 SDK，使用 NuGet 官方源。在 cdd 目录执行 ./publish_win64.sh 或 PowerShell 的 ./publish_win64.ps1。等效命令为 `dotnet publish -c Release -r win-x64 --self-contained true -o dist/CcdVisionStudio`。发布脚本不依赖测试项目。

Linux x64 可运行 `dotnet run --project Tests -c Release -- ./dist/verified-examples`，使用 OpenCV 原生库检查像素运算、模板、定位、配置原子性、真实回环 HTTP 及合成样本。测试目录为生成目标，请使用空目录。

投产前在目标 Windows 电脑核对窗口缩放、相机参数回读、遮挡与断线、重复触发帧时序、实际 OK/NG 样本的误报漏报和节拍。合成图结果不代表现场检测精度。软件不承担安全联锁功能。
