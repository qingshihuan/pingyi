# 截屏释义

简体中文 · [English](README.en.md)

Windows / Ubuntu 桌面截图工具，支持识字、翻译、图片描述、提示词反推和本地二维码解析。**截图识字与翻译共用一个当前多模态模型**，图片描述与提示词反推也沿用同一选择。

[下载语音听写版](https://github.com/qingshihuan/pingyi/releases/latest) · [v0.11.1 更新说明](docs/releases/v0.11.1.md) · [保留的无语音版 v0.10.5](https://github.com/qingshihuan/pingyi/releases/tag/v0.10.5)

Windows 截图先显示原始像素，框选后才编码选区。三屏实测、复测方法及框选后的分段计时见[截图性能报告](docs/CAPTURE_PERFORMANCE.md)。

## 新模型架构

只有已验证支持 **图片输入和文本输出** 的模型才能设为当前模型。获取 API 模型列表不等于验证图片能力；纯文本或未验证模型可以保留在管理列表中，但不能选作当前模型。请求失败时显示错误，不会静默切换模型或云服务。

已彻底移除 PaddleOCR、百度云 OCR、Google Cloud Vision、传统 OCR 配置与依赖、Python/Argos 翻译引擎以及轻量模式。没有传统 OCR 预识别、纠错链或离线翻译回退。用户已有的下载文件留在原处供回滚使用，新安装包不再包含这些组件。

## 首次设置

在首次引导中选择本地模型，或点 **连接本地或云端 API**。模型通过验证并保存后，进入可跳过的 **语音设置**。已经完成引导的用户可从首页 **模型配置引导** 再次进入。

**本地模型** 可直接在引导中选择、下载和验证。**已有 API 服务** 按以下步骤连接。

1. 进入 **设置 → API 模型管理**，统一添加云端 HTTPS 服务或 Ollama、LM Studio 等本地 API 服务。每个服务保留独立密钥与模型列表。
2. 获取模型列表，或手动填写模型 ID，分别点击 **测试文字能力**、**测试图片能力**。测试只发送合成内容；远程服务可能计费。图片测试使用随机内容，答案只出现在图片中。
3. 在 **当前模型** 页选择已验证的模型，然后 **保存并应用**。所有模型任务使用这个选择。

设置分为五个页面：**当前模型、API 模型管理、本地模型管理、快捷键、通用设置**。本地与云端 API 在同一列表管理；已有服务标识、模型能力和密钥引用保持兼容。打开设置、获取模型列表不会自动选择模型或开始推理。托管模型设置会在文字和图片验证均通过后设为当前模型。

首次配置和**设置 → 本地模型管理**都提供两款模型。先选模型，再点**下载并使用**。已有文件会显示**验证并使用**，未完成下载可续传。应用会补齐缺少的组件，通过识字和翻译测试后才保存。配置期间可取消，也可直接连接本地或云端 API。

展开**后端与设备**可指定后端和显卡。默认自动检测，优先使用可用显卡，必要时回退 CPU。已有选择会保留。**恢复自动**会取消显卡绑定，应用后生效。单独更新或切换后端、刷新设备和设置备用源请打开**高级设置**。详见[后端管理](docs/RUNTIME_SWITCHING.md)和[下载来源](docs/RUNTIME_DOWNLOADS.md)。

| 设备与偏好 | 手动可选的本地模型 | 首次下载量 |
| --- | --- | --- |
| 纯 CPU、小显存，重视短句速度 | Qwen3.5 0.8B Q4，小字与数字建议核对 | 约 0.69 GiB |
| 日常截图、识字与翻译 | Qwen3.5 2B Q4，首次配置的默认选择 | 约 1.82 GiB |

下载量包含模型和视觉组件。实际内存、显存和速度取决于选区、上下文与硬件。旧版其他托管模型的文件保留。原来使用这些模型的用户需重新选择并验证。外部 API 模型不受此限制。打开设置只查文件信息，应用或冷启动时校验完整性。完整的临时文件校验通过后直接恢复，续传范围异常时最多重新请求一次。

手动输入模型 ID 并通过两项能力测试后，本地回环服务的模型列表接口若返回 404 或 405，可以直接调用已选模型。其他错误仍会提示。未验证模型的数量包含本地和云端 API。

### 从 GitHub 更新应用

在**通用设置 → 软件更新**或托盘菜单中点击**检查更新**。确认**下载并重启更新**后，程序下载[官方正式版](https://github.com/qingshihuan/pingyi/releases/latest)中对应系统的完整便携包，核对大小、SHA-256、版本和运行组件，再重启一次。首次从 v0.10.4 及更早版本升级需要手动安装或解压一次。

正常权限下，Windows 和 Ubuntu x64 使用当前用户数据目录下的 `app-updates`，沿用原启动入口、设置和模型。新版初始化成功后才切换入口。下载、校验或试启动失败会保留原版。系统安装目录和系统包记录的版本不变。以管理员或 root 身份运行、缺少适用包或校验信息时，请使用发布页。启动检查默认关闭，开启后仅查询版本，下载需要单独确认。

### 可选的语音设置

语音听写和译文朗读分别选择、独立启用。初始选择优先保留已保存的语音偏好，其次复用已安装的兼容语音包。**使用推荐** 只调整选择，点 **下载并启用** 才会下载。按钮显示预计剩余下载量，扣除已安装的包和可续传部分。

**跳过，开始使用** 始终位于底部。跳过、按 Esc 或关闭语音页都会保留已验证的翻译模型和原语音偏好。下载中跳过会停止安装队列，已安装的包及可续传文件保留。引导期间不会打开麦克风。以后可在 **通用设置 → 语音听写与朗读设置** 更改选择。

推荐依据是翻译验证后实际使用的设备、CPU 逻辑线程数、当时的可用内存和 AVX2 支持。语音推理始终使用 CPU。下表是初始建议，实际速度取决于设备和负载。

| 建议 | 翻译使用独立显卡 | 翻译使用 CPU、共享显存、API 或设备未知 |
| --- | --- | --- |
| 优先 Qwen3-ASR 多语听写 | 至少 8 线程、4 GiB 可用内存 | 至少 10 线程、5 GiB 可用内存 |
| 优先 Qwen3-TTS Q4 多语朗读 | 至少 12 线程、6 GiB 可用内存且支持 AVX2 | 至少 14 线程、7 GiB 可用内存且支持 AVX2 |

未达到对应条件时分别推荐 X-ASR 和 MeloTTS。无法读取可用内存时推荐轻量组合。不支持 AVX2 时不提供 Qwen3-TTS。喜欢边说边看中英识别结果的用户可以手动选 X-ASR。

## 输入翻译、听写与朗读

从首页点 **输入 / 听写**，或从托盘选择 **输入翻译与听写**。可输入、粘贴或修改截图识别的原文。Enter 换行，Ctrl+Enter 或 **翻译** 提交当前文字。修改时会取消旧翻译、清空旧译文并停读。

在 **通用设置 → 语音听写与朗读设置** 或原文旁的 **语音设置** 下载所需的语音包。可用 **试听** 比较音色和语速，点 **保存** 应用选择。只用键盘无需下载。语音包使用 CPU，不改变翻译模型和显卡选择。

| 功能 | 中英轻量包 | 多语包 |
| --- | --- | --- |
| 听写 | X-ASR 480 ms INT8，约 128 MiB，边说边预览 | Qwen3-ASR 0.6B INT8，约 838 MiB，停顿后按句识别 |
| 朗读 | MeloTTS 中英，约 159 MiB | Qwen3-TTS 0.6B CustomVoice Q4，约 820 MiB，需 AVX2，可选九种音色 |

- 点 **听写**，看到“正在听”再说话，点 **结束** 后插入光标位置或替换选中文字。单次最多 60 秒，长时间无声自动结束。Esc 或 **取消** 丢弃本次听写。请允许应用访问默认麦克风。
- 校对后点击 **翻译**。使用远程服务时，每次单独确认是否发送当前文字。听写和朗读在本机完成，无云端语音回退，不保存录音、转写或译文历史。
- 点击完整译文旁的 **朗读**，可暂停、继续或停止。多语包支持中、英、日、韩、法、德、西、意、葡、俄语。默认按译文语言选音色。Qwen3-TTS 变速会改变音调。
- 两种听写包和 MeloTTS 来自 GitHub，Qwen3-TTS 来自 Hugging Face。下载可中断续传，校验通过后安装至模型目录下的 `speech`。离线使用时请提前下载，Ubuntu 桌面需可用的 PulseAudio 兼容服务或 ALSA。

## 截图与隐私

首页和运行状态详情会自动更新：保存配置后立即刷新，窗口可见时每两秒检查本地模型状态。API 的“已验证”表示已保存图片与文字能力测试结果，不代表本次检查了实时连通性或额度。刷新不联网请求 API、不下载或启动模型，也不覆盖设置草稿。

主界面点击截图，Windows 默认快捷键为 `Ctrl+Alt+D`，Linux X11 为 `Ctrl+Shift+D`，可在快捷键页录入或修改。Wayland 使用系统截图 portal，全局快捷键由桌面设置绑定，详见 [Linux 截图说明](docs/LINUX_CAPTURE.md)。

自动任务先在本地检测二维码。命中后直接显示结果，正常扫描未找到二维码才进入识字和翻译。解码失败或超时时暂停，不会自动发送选区。可重试或手动选择文字翻译、图片描述或提示词反推。没有模型仍可解析二维码，其他任务可在结果窗打开设置，配置后重试。

模型报告识字被截断时暂停翻译。译文被截断时保留已有内容并提示。重试前可复制部分结果，提示不会写入正文。混合语言翻译会要求模型保留已有的目标语言内容。

远程发送弹窗提供“取消”“同意并继续”和“同意并不再提示”。记住的授权在重启后仍生效，仅用于同一服务、地址、协议与模型的截图识字、翻译和图片分析；新目标需重新确认。可在“通用设置 → 恢复远程发送确认”清除。授权保存在现有本地配置中，不包含密钥、截图或文本；浏览器扩展仍独立确认。

截图、识别和翻译结果保留在内存中，不写入持久历史。云端请求将所选内容发给当前服务，服务商可能计费并适用其数据政策。本地推理只向配置的回环服务发送内容；下载和主动检查更新需要联网，正常本地推理不需要云端 API。

## 配置迁移与 API Key

保留现有本地密钥存储方式：Windows 沿用 DPAPI 文件，Linux 沿用已有 Secret Service 集成及仅内存回退，不强制引入新的系统凭据库。用户配置、密钥目录及迁移备份均被 Git 忽略。文档示例、发布包和错误提示不得包含真实密钥。

配置升级到 schema 16 时保留服务标识、按目标地址隔离的密钥、语言及快捷键。首次保存前将原文件复制为 `settings.json.pre-v16.bak`，已有备份不覆盖。旧任务使用不同模型或能力未验证时，等待用户选择当前模型。迁移不自动删除本地密钥、外部服务或下载模型，详见 [迁移与回滚](docs/CONFIGURATION_MIGRATION.md)。

当前完全版继续使用 `%LOCALAPPDATA%/PingYiComplete` 或 XDG 下的 `pingyi-complete`；旧标准版的独立目录保留在原处，不自动合并。升级前请退出程序并备份配置和密钥；测试开发版可设置 `PINGYI_CONFIG_DIR` 使用隔离目录。

## 开发与验证

需要 .NET 10 SDK。Python 仅用于开发和发布检查，不参与应用推理。

构建语音设备与 Qwen3-TTS 库需要 Python 3.12+、CMake 和 C/C++ 编译器（Windows 使用 Visual Studio x64 C++ 工具）。发布脚本自动构建。普通开发构建如需使用语音，可在构建后运行 `python scripts/build-speech.py src/PingYi.App/bin/Debug/net10.0`。下载的依赖源代码会校验 SHA-256。

```powershell
dotnet restore PingYi.slnx
dotnet build PingYi.slnx -c Release
dotnet test PingYi.slnx -c Release
python -m unittest discover -s scripts -p "test_*.py"
python scripts/audit-secrets.py
```

最后一条命令检查暂存区实际内容；提交后、推送前再运行 `python scripts/audit-secrets.py --ref HEAD`。发布脚本检查解包目录，拒绝旧引擎、传统 OCR 库和私有配置。安装包保留 .NET、llama.cpp CPU/Vulkan 与许可证；模型权重仅在用户主动下载时获取。

Windows 打包先运行 `python scripts/prepare-llama-runtime.py --runtime win-x64 --destination artifacts/llama-runtime/win-x64`，再运行 `scripts/publish.ps1 -Version <版本号> -LlamaRuntimeSource artifacts/llama-runtime/win-x64`。Linux 使用 `PINGYI_LLAMA_RUNTIME_SOURCE` 和 `bash scripts/publish.sh <版本号>`。这些命令仅生成本地产物，不发布 GitHub Release。

## 文档

[架构](docs/ARCHITECTURE.md) · [设置说明](docs/CONFIGURATION_CENTER.md) · [API 协议](docs/THIRD_PARTY_API.md) · [配置迁移](docs/CONFIGURATION_MIGRATION.md) · [更新记录](CHANGELOG.md) · [后端管理](docs/RUNTIME_SWITCHING.md) · [浏览器扩展](docs/BROWSER_EXTENSION.md) · [第三方许可](THIRD_PARTY_NOTICES.md)

## 历史视频

下列视频为 v0.7.0 历史资料，其模式选择、设置布局和传统 OCR 行为不代表当前架构。

<!-- screen-insight-videos:start -->
## 软件介绍与设置视频下载

**一键部署本机轻量大模型，让截图翻译、图片描述和参考提示词成为桌面常用能力。二维码由独立的本地解码器处理，不需要模型。**

| 软件介绍 · 60 秒 | 首次设置 · 1 分 50 秒 |
| --- | --- |
| [![软件介绍](docs/videos/intro-poster.jpg)](https://github.com/qingshihuan/pingyi/raw/refs/heads/main/docs/videos/screen-insight-intro-zh-CN.mp4) | [![首次设置教程](docs/videos/setup-poster.jpg)](https://github.com/qingshihuan/pingyi/raw/refs/heads/main/docs/videos/screen-insight-setup-zh-CN.mp4) |
| [下载介绍 MP4](https://github.com/qingshihuan/pingyi/raw/refs/heads/main/docs/videos/screen-insight-intro-zh-CN.mp4) | [下载设置 MP4](https://github.com/qingshihuan/pingyi/raw/refs/heads/main/docs/videos/screen-insight-setup-zh-CN.mp4) |

**点击封面或下方链接下载 MP4，再用本地播放器打开。GitHub 文件预览页不提供这两支视频的在线播放；“文件过大，无法显示”不代表视频损坏。**

Remotion 制作，1080p／30fps，中文字幕与原创配乐，无旁白。使用 v0.7.0 原生界面和合成示例；流程动画不是实测耗时。[下载、播放说明与源码](docs/videos/README.md) · [旧版升级与重启排障](docs/WINDOWS_UPGRADE.md)

<!-- screen-insight-videos:end -->
