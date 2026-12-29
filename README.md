# Token Meter 1.3.1

Windows 本地 Codex 插件。打开有记录的 Codex 会话，把鼠标放在输入框下方的灰色读数上约 0.3 秒，即可查看详情。读数位于模型选择器和上下文圆环左侧，鼠标点击会穿透到原窗口。窗口变窄时自动减少显示项目。切到其他应用时隐藏。

![桌面实测](composer.png)

[浅色悬停预览](demo-light.png) · [深色悬停预览](demo-dark.png)

## 安装

适用于 Windows x64，需安装 Codex Desktop、Codex CLI、PowerShell 7 和 .NET Framework 4.8。可用下面的命令获取源码并安装。首次安装时脚本会调用 Windows 自带的 C# 编译器。

```powershell
git clone https://github.com/fxilflabur/codex-token-meter.git
Set-Location -LiteralPath ./codex-token-meter
./install.ps1
```

也可从 [v1.3.1 发布页](https://github.com/fxilflabur/codex-token-meter/releases/tag/v1.3.1) 下载预编译的 `Token-Meter-1.3.1.zip` 和 `install.ps1`，在同一个空目录中运行以下命令。

```powershell
Expand-Archive -LiteralPath ./Token-Meter-1.3.1.zip -DestinationPath ./token-meter
./install.ps1
```

安装脚本会注册个人插件市场、启用插件并启动读数。若个人安装目录已存在不同版本，脚本会停止并保留原文件。插件使用本机 Codex 的会话记录和 Windows 辅助功能，不能在 Web 或手机上直接运行。

## 主聊天和侧边聊天

两个输入框分别显示自己的读数。右侧第一次收到模型用量前显示 `— tok/s`。切换侧聊标签页时清除旧读数，关闭侧聊或切到浏览器标签页时只隐藏右侧读数。两边可以分别悬停查看详情。

![主聊天已有用量，侧边聊天等待首次响应](split.png)

主聊天只按独立会话匹配标题。侧聊按当前主会话的活动标签页取得会话 ID，并复核父子关系。即使侧聊继承了主会话名称，也不会混用两边的数据。如果多个独立会话同名或侧聊归属无法确认，对应位置使用占位符。MCP 工具 `get_meter_stats` 分别返回 `reading` 和 `side_chat.reading`。

## 使用

- 底栏优先显示带 `≈` 的流式速度估算，例如 `≈49.4 tok/s`。计时缺失、输出过短或还在匹配时，用 `均` 显示有效速度，例如 `均41.1 tok/s`。两个速度都没有时显示破折号。读数按模型响应更新。
- 悬停面板同时显示流式速度、有效速度和本次 TTFT。下方保留最近已完成用户轮次的 TTFT 范围。一次用户提问可以包含多次模型调用，因此最后一次调用的延迟可能超出这个范围。
- 切换会话时先显示仪表图标和“— tok/s”。读到当前会话的数据后恢复完整读数。连续切换时丢弃已离开会话的读取结果，旧会话的悬停详情也会清空。
- 输入法候选框不参与读数布局。候选框出现、变宽或关闭时，读数保持在模型选择器左侧，不主动隐藏、移动或缩短。候选框可以自然遮住重叠部分。鼠标在候选框上选字时不会触发读数详情。
- 客户端重建输入框时最多保留旧位置 1.8 秒，只显示占位符。只要仍能定位新输入框，即使用量读取时间较长也会保留占位。切换应用、最小化或弹出菜单时不保留。
- 在系统托盘右键单击灰色仪表图标，可选“只显示速度”或“退出并停用”。退出会记住停用状态。
- 重新显示时，双击个人安装目录下的 `%USERPROFILE%\.codex\plugins\token-meter\bin\TokenMeter.exe`，或在已加载插件的聊天里选择 Token Meter 并说“显示输入框旁的 Token 速度”。
- 客户端加载插件的本地 MCP 服务时，会尝试恢复之前启用的读数。没有添加 Windows 开机启动项。退出桌面端约 15 秒后，显示程序会退出。启动客户端后如果插件还未加载，可直接双击上面的程序。
- 未唯一匹配到会话、刚开始新对话或暂时没有记录时，缺失项显示为破折号。若有同名对话，可以给其中一条改名。没有合适空位时隐藏读数。
- 输入框本身由客户端管理。插件借助 Windows UI Automation 找到会话标题和编辑器控件，通过透明浮层显示数字。桌面端将来更改控件结构后可能需要适配。

## 读数怎么算

| 项目 | 口径 |
| --- | --- |
| 上下文 | 最近一条模型用量的 `total_tokens` 除以记录中的 `model_context_window`。容量随模型变化。 |
| 缓存 | 从最近一次上下文压缩开始，或从会话开始，所有请求的缓存输入之和除以输入之和。 |
| 未命中 | 同一段中，跳过首个请求后，有输入且缓存输入为零的请求次数。部分命中不算整次未命中。 |
| 首轮 | 当前上下文段首个请求的全部输入，含系统和任务上下文。 |
| 读取 | 最新上下文总量扣除首轮输入和该段所有输出后的估计值，包含后续用户输入、工具返回和上下文变化。 |
| 思考 | 该段累计 `reasoning_output_tokens`。 |
| 写入 | 该段累计输出减去推理输出，包含模型生成的工具调用。 |
| 流式速度 | 对同一次响应的正文和工具调用分别计时。取输出量减推理量，每个输出项再扣 1 个 token 近似首个到达的 token，除以这些输出项的持续时间之和。排除首字之前的等待和各输出项之间的推理时间。 |
| 有效速度 | 最近一次模型响应的输出 token 数（含推理）除以从本次请求边界到用量落盘的秒数，包含首字等待。起点取本轮开始、上一条响应或之后最后一次工具返回。旧格式按相邻用量记录间隔估算，可能含工具等待。 |
| 本次 TTFT | 从上述请求边界到第一个非推理输出项开始的时长估算。若模型先调用工具，按工具调用开始时间计，未必是用户看到正文的时间。 |
| 最近若干轮 TTFT | 当前会话最近最多 20 个已上报的完整用户轮次的 `time_to_first_token_ms` 最小值和最大值。轮次结束时更新，无样本显示破折号。 |
| 本轮输入、输出 | 从本轮用户请求开始，按所有模型调用累加。缓存包含在输入中，推理包含在输出中。重复传入上下文会使累计输入远大于窗口容量。 |

四段为基于用量记录的估算。上下文压缩后开始新的一段，保留会话级 TTFT。若记录不足以可靠拆分，构成值留空。K 和 M 分别表示千和百万。以上值不表示订阅额度、价格或剩余费用。

## 流式计时的依据和限制

在这台电脑的 Codex Desktop 上，插件把本地事件日志中同一会话、轮次和时间段的输出项起点与会话文件的完成时间按类型和 ID 逐一匹配。仅接受顺序一致、匹配唯一且计时完整的样本。若输出时段合计不足 1 秒或非推理输出少于 20 个 token，面板显示“样本过短”。日志可能稍晚写入，插件会短暂重查当前样本。若旧日志已轮转，不会用其他会话或历史均速来填补。

实测示例中，647 个输出 token 里有 74 个推理 token，剩余 573 个，首项再扣 1 个。流式速度约为 572 ÷ 11.58 ≈ 49.4 tok/s，有效速度为 647 ÷ 15.73 ≈ 41.1 tok/s，本次首个输出项约在 4.14 秒后开始。

[OpenAI 的延迟测量指南](https://developers.openai.com/api/docs/guides/latency-optimization)建议按首尾文本增量和实际文本 token 数测量可见输出速度。本机没有逐 token 时间戳、首个数据包的精确 token 数，也没有可供每个响应可靠配对的完整增量记录。因此这里用输出项边界估算，包含模型生成的工具调用内容。网络分批、重试、到达时间和写入延迟会产生误差，无法由此反推服务端 GPU 的精确解码速率。

本机验证时，在能同时找到轮次起点、首个非推理输出项和客户端 TTFT 的 16 个已完成样本中，15 个起点差异在 4 毫秒以内，另一个约 1.99 秒。该检查仅验证起点近似程度，不能证明流式速度的精度。

## 本地数据

插件只读本机 Codex 的 `state_5.sqlite`、匹配会话的 `sessions` 记录和 `logs_2.sqlite` 中对应的输出事件时间、类型与 ID。显示侧聊时还读取 `.codex-global-state.sqlite` 中当前主会话对应的标签页记录。首次按块扫描会话，以后读取新增部分。每栏最多保留四个会话的内存统计。窗口标题只用于本机匹配。MCP 返回指标，不返回消息、提示词、标题、路径或登录信息。插件本身不联网、不请求模型。显示程序只在 `%LOCALAPPDATA%\CodexTokenMeter` 下写入开关标记，不保存对话和截屏。测试程序显式使用 `--capture` 或 `--split-check` 时会截取底部控件行。

## 开发和验证

插件根目录是 `token-meter`，新建个人市场时的插件标识为 `token-meter@local-personal`。Python 3.11 可运行测试。请从干净的源码目录构建，不要改动 Codex 缓存目录。

```powershell
# 在本目录运行
./build.ps1
./build.ps1 -Test
./Checks.exe --transitions
./Checks.exe --alignment tests/vector
python tests/test_metrics.py
python tests/test_side_chat.py
./install.ps1
python tests/host.py
./Checks.exe
./token-meter/bin/TokenMeter.exe --probe | Out-String
./token-meter/bin/TokenMeter.exe --status | Out-String
```

`install.ps1` 适用于首次安装或同一套文件的重复注册。安装目录已有不同文件时会停止，以免覆盖本地修改。更新时比对个人市场源目录，只替换确认属于本插件的文件，提升版本，再用 `codex plugin add token-meter@local-personal` 重新安装。`--probe` 检查桌面控件和匹配结果，`--status` 检查环境变量 `CODEX_THREAD_ID` 所指的执行线程。两个线程可能不同。

## 停用与卸载

```powershell
& "$HOME/.codex/plugins/token-meter/bin/TokenMeter.exe" --hide | Out-String
codex plugin remove token-meter@local-personal
```

卸载后个人市场仍可保留插件源供重装。彻底清理时只需移除个人市场中对应的 token-meter 条目与本插件目录，保留其他插件和市场配置。

## 许可证

Token Meter 采用 [MIT + No Capture License 1.1](LICENSE)（`LicenseRef-MITNC-1.1`），版权归 fxilflabur 所有。源码公开可读，许可包含针对特定主体和用途的限制，未获 OSI 开源认证。符合许可条件的使用者可以使用、修改、再分发和商用，分发时须保留完整许可证和版权声明。详见 [MITNC 上游说明](https://github.com/the-shop/mitnc/tree/v1.1)。

第三方内容仍受各自许可约束，详见[第三方声明](token-meter/THIRD-PARTY-NOTICES.md)。

## 致谢

感谢 [Lumidarin](https://github.com/Lumidarin) 开发的 Antigravity 插件 [agy-capsule v2.0.2](https://github.com/Lumidarin/agy-capsule/tree/v2.0.2)。Token Meter 的底栏摘要和悬停面板参考了它的[信息排版](https://github.com/Lumidarin/agy-capsule/blob/v2.0.2/agy-capsule/sidecars/agy_capsule/ui.mjs)，尤其是缓存命中率、上下文占用条，以及“首轮、读取、思考、写入”四项并列的展示方式。

Token Meter 的 Windows 浮层和 Codex 用量统计采用独立的 C# 实现。agy-capsule 的代码采用 [MIT 许可](https://github.com/Lumidarin/agy-capsule/blob/v2.0.2/LICENSE)。上游版权与许可全文见[第三方声明](token-meter/THIRD-PARTY-NOTICES.md)。
