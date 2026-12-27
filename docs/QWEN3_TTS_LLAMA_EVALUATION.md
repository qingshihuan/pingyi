# Qwen3-TTS 0.6B 与 llama.cpp 兼容性实测

2026-12-27 · 截屏释义完全版 0.11.2-local.2 · Windows 11 x64 · [测量数据、文件校验值与对照记录](performance/qwen3-tts-2026-12-27.json)

**建议保留现版 qwentts.cpp 朗读引擎。** 本机的 llama.cpp b12977 原版可以合成语音，但不能用 `voice` 选择这套 CustomVoice 权重里的九种音色。给音频模块补上音色选择后，九个名字都能用。调优后，两张显卡和纯 CPU 的合成吞吐仍约为现版的一半。纯 CPU 连续朗读接近实时，几乎没有余量。

如果目标是减少安装和维护负担，优先考虑[让听写与翻译共用现有运行库](QWEN3_ASR_GGUF_EVALUATION.md)，将专用朗读组件改为用户选择 Qwen3-TTS 时按需准备。这里只验证可行性，未更换桌面端引擎、安装包或模型。

## 先看实际等待

同一行采用相同的文本、音色、语言和顺序。每个配置先用一条短句预热。7900 XT 每组测 29 段，6650 XT 和 CPU 每组各测 9 段，均覆盖全部音色。速度是输出音频总时长除以合成总用时，1× 表示刚好跟上播放。首包指提交请求至接收到首批 4,096 字节浮点 PCM，约 43 毫秒音频。首包和整句耗时取中位数。

| 设备 | 引擎 | 新进程首包 | 预热后首包 | 整句合成 | 合成速度 | 目标卡显存峰值 | 进程私有内存峰值 |
|---|---|---:|---:|---:|---:|---:|---:|
| RX 7900 XT | 现版 | 1.07 s | 18.5 ms | 0.55 s | 9.28× | 1,834 MiB | 2,218 MiB |
| RX 7900 XT | llama.cpp 调优版 | 3.25 s | 1,265 ms | 1.29 s | 4.40× | 2,060 MiB | 3,262 MiB |
| RX 6650 XT | 现版 | 1.09 s | 38.2 ms | 1.00 s | 4.69× | 1,798 MiB | 2,193 MiB |
| RX 6650 XT | llama.cpp 调优版 | 4.37 s | 2,611 ms | 3.05 s | 2.08× | 2,022 MiB | 3,198 MiB |
| Ryzen 9 9950X | 现版 | 0.77 s | 70.4 ms | 2.63 s | 2.09× | 0 MiB | 2,044 MiB |
| Ryzen 9 9950X | llama.cpp 调优版 | 6.31 s | 5,485 ms | 5.49 s | 0.98× | 0 MiB | 2,900 MiB |

- **点一次朗读。** 当前的 [SpeechWorker](../src/PingYi.Infrastructure/Speech/SpeechWorker.cs) 会在朗读任务内创建引擎。新进程首包包含创建测试子进程、载入权重、合成和本机传输，使用同一条 Vivian 短句，每种组合交错启动三次取中位数。保留系统文件和着色器缓存。现版通过精简的 Python 子进程调用已安装的原生 DLL，对照版用本机 HTTP。两者都不含桌面界面、音频设备或实际放音延迟。
- **连续朗读。** [b12977 的 Qwen3-TTS 音频模块](https://github.com/ggml-org/llama.cpp/blob/b12977/tools/mtmd/mtmd-helper-gen.cpp#L534-L569) 通常累计 72 帧才解码一批，约 5.76 秒音频，短句在结束时输出余量。7900 XT 调优版中有 13/29 段的首包和完成时间相差不到 10 毫秒，现版为 0/29。这个窗口与解码器的状态有关，直接减小常量可能损伤衔接。
- **显存。** 每个引擎独立运行，用 Windows D3DKMT 按进程和物理显卡查询本地显存，采样线程每次查询后等待 19 毫秒。表中取目标显卡从启动到整轮结束的采样峰值，可能漏掉瞬时尖峰。另一张卡仅有少量初始化占用。私有内存与显存不可直接相加。未同时加载翻译、ASR 或其他 TTS 模型。

## 音色确实切换了吗

[Qwen 的模型配置](https://huggingface.co/Qwen/Qwen3-TTS-12Hz-0.6B-CustomVoice/blob/main/config.json) 列出九个说话人。兼容权重中能找到对应的九个特殊标记。[原版服务](https://github.com/ggml-org/llama.cpp/blob/b12977/tools/server/server-context.cpp#L7060-L7149) 没有为这套权重列出预设音色，[原版生成流程](https://github.com/ggml-org/llama.cpp/blob/b12977/tools/mtmd/mtmd-helper-gen.cpp#L220-L309) 也没有把所选说话人的标记送入模型。

**固定输入的反证。** 纯 CPU、16 线程、种子 42，重复请求一条中文短句，顺序为 Vivian、Serena、Vivian、虚构音色。原版四次都返回成功，均为 80,640 个样本，浮点 PCM 的 SHA-256 完全相同。实验版前两次输出不同，切回 Vivian 后逐字节复现第一次，虚构音色返回 HTTP 500。记录见 JSON 的 `cpuVoiceControl`。Vulkan 下重复请求的波形会变化，因此另做音色比对。

**隔离适配。** 保留原版服务器和计算库，只在测试副本重编了 `mtmd.dll`。实验接口借用 `lang` 传递语言和音色名，例如 `zh:vivian`，查找 `<|spk_vivian|>`，在语言标记组后插入与文本填充向量相加的音色向量。Dylan 和 Eric 的中文分别使用北京话、四川话配置。没有克隆声音或传入参考录音。这种临时参数和无效音色的 500 响应都不适合作为正式接口。

用 [3D-Speaker CAM++ 中英模型](https://huggingface.co/csukuangfj/speaker-embedding-models/blob/main/3dspeaker_speech_campplus_sv_zh_en_16k-common_advanced.onnx) 比较合成样本。每段音频重采样到 16 kHz，与现版九种音色的参考向量逐一计算余弦相似度。跨句比对排除相同文本，使用其余中英文向量的归一化均值，记录最相似的音色是否为目标。日、韩语作为额外观察。下表为 7900 XT 的跨句命中数。

| 音色 | 现版 | 基础适配版 | 调优版 | 测试范围 |
|---|---:|---:|---:|---|
| Vivian | 3/3 | 3/3 | 3/3 | 中、英 |
| Serena | 2/3 | 3/3 | 3/3 | 中、英 |
| Uncle_Fu | 3/3 | 3/3 | 3/3 | 中、英 |
| Dylan | 3/3 | 3/3 | 3/3 | 中文方言、英 |
| Eric | 3/3 | 3/3 | 3/3 | 中文方言、英 |
| Ryan | 3/3 | 3/3 | 3/3 | 中、英 |
| Aiden | 3/3 | 3/3 | 3/3 | 中、英 |
| Ono_Anna | 3/4 | 4/4 | 3/4 | 中、英、日 |
| Sohee | 4/4 | 4/4 | 4/4 | 中、英、韩 |
| **总计** | **27/29** | **29/29** | **28/29** | 其中中文均为 18/18 |

原版在同一句中文的九个请求中只命中 3 个。调优版唯一未命中的 Ono_Anna 英文跨句与 Sohee 相似度 0.377，与目标为 0.369。换用现版相同英文句子比对，该段最接近 Ono_Anna，相似度 0.790。调优版中英文同句比对合计 27/27。现版本身跨句也有两次偏差，不能把单次分类结果等同于音色切换错误。6650 XT 与 CPU 的调优版各自九段均命中。

## 听感和读音

- 试听时对齐峰值，以减少音量差异的影响。Vivian 的中文、Ryan 的英文和 Eric 的四川话都能听清。基础适配版 Serena 的第一句中文更轻，分句间换气明显，时长从 4.24 秒变为 7.36 秒。日语与韩语各只抽听一段。
- Ono_Anna 的中文提醒句差异最明显。现版长 5.84 秒，基础适配版长 10.64 秒，句中停顿长、尾音偏轻。调优版长 8.40 秒，开头有明显气声，原始均方根振幅约为现版的 56%。两套权重都存在音色间的音量变化。
- 7900 XT 的 29 组配对样本，现版与调优版 [DNSMOS P.835](https://github.com/microsoft/DNS-Challenge/blob/master/DNSMOS/dnsmos_local.py) 总体预测均分为 3.33 和 3.36，基础适配版为 3.36。按参考实现将短音频重复到至少 9.01 秒，取非个性化校准值。此指标主要衡量信号与噪声，无法确认韵律、情感和自然度有提升。全部 180 段统计样本均为有限值，未出现满幅削波。
- 本地 Qwen3-ASR 0.6B Q8 回听 7900 XT 每组 18 段中文、9 段英文。现版与调优版分别有 0/315 和 1/315 个中文字差异，英文为 1/108 和 0/108 个词差异。两边各有一次偏差。6650 XT 调优版英文有 2/36 个词差异，集中在 Sohee。纯 CPU 现版有 1/105 个中文字符差异。只记录编辑距离和计数，不保留回听文本。样本只覆盖两句中文、一句英文，识别器和合成器都可能引入误差。

## 模型、资源与复测条件

| 项目 | 本机现版 | llama.cpp 实验版 |
|---|---|---|
| 模型 | [Serveurperso Q4_K_M](https://huggingface.co/Serveurperso/Qwen3-TTS-GGUF/tree/b7ee2e8c7459c3bea99da23e3d178125a7d1713c) 的 talker 和 codec | [super-libre CustomVoice GGUF](https://huggingface.co/super-libre/Qwen3-TTS-12Hz-0.6B-CustomVoice-GGUF/tree/c6811c20a63867038f0cda17ef2db6909a743964) 的 Q4_K_M 主模型和 BF16 mmproj |
| 两个权重合计 | 820.02 MiB | 919.47 MiB |
| 调用方式 | [项目语音封装](../packaging/speech/voice.cpp) 的 CPU 与 Vulkan 动态库 | [b12977](https://github.com/ggml-org/llama.cpp/releases/tag/b12977) 的 CPU 与 Vulkan 服务，回环地址、单请求、关闭网页和网络下载 |
| CPU 调优 | 原生默认线程策略 | 上下文 1,024，批量 256，微批量 128，16 线程 |
| GPU 调优 | 现有 AMD 兼容设置 | 同样的 AMD 兼容设置，上下文 1,024，批量 256，微批量 128，4 个 CPU 线程 |

- 两组都基于 [Qwen3-TTS 12Hz 0.6B CustomVoice](https://huggingface.co/Qwen/Qwen3-TTS-12Hz-0.6B-CustomVoice)，权重组织和量化不同。现有文件不能直接交给此版 llama.cpp。即使省去本机两份合计 43.39 MiB 的专用 DLL，新增权重仍会使本机已安装体积净增约 56 MiB。这里仅估算包含 Qwen 朗读的本机文件，未计压缩、过渡期双份权重或额外适配库。
- 机器为 Ryzen 9 9950X、96 GiB 内存、Windows 11 26300。两张显卡分开测试。测试时速度设为 1，单声道 24 kHz，种子请求值 42，温度 0.9，top-k 50，top-p 1，重复惩罚 1.05，生成上限 640。所有统计样本都短于上限。采样器实现不同，未要求跨引擎波形相同。
- 基础适配版采用上下文 2,048、默认批量和 4 个 CPU 线程。7900 XT 为 4.05×、2,656 MiB，6650 XT 为 0.74×、2,597 MiB，CPU 为 0.73×。调优版 Vulkan 按 [SpeechProvider](../src/PingYi.Infrastructure/Speech/SpeechProvider.cs) 关闭 COOPMAT、F16、GRAPH_OPTIMIZE、INTEGER_DOT_PRODUCT、MMVQ 和 ASYNC。多项设置一起改变，不能将收益归于单个开关。CPU 在 2,048 上下文下改为 16 线程得 0.89×，在 1,024 上下文下 8 线程为 0.95×，16 线程为 0.98×。
- 测试句均为另写的合成评测材料。中文分别为“清晨的阳光照进书房，窗外传来几声鸟鸣。”与“周六下午三点，请把蓝色的文件夹放在桌上。”英文为“After the rain, we walked to the station and bought two tickets.”，另测 Ono_Anna 日文和 Sohee 韩文各一段。预热与新进程测试统一使用短句“请听一段简短的语音”。
- JSON 中 `native` 为现版，`stock` 为原版，`adapt` 为基础适配版。主表调优版分别对应 `compact-v1`、`tuned-v0` 和 `small16-cpu`。记录包含 180 段合成结果，原版的最后三段是额外对照。新进程测试单列 18 次。合成结果不含用户数据、录音、参考声纹或识别文本。
- 本次没有覆盖 Ubuntu、CUDA、ROCm、其他硬件、长文拼接、实际扬声器首声或多模型并发。不能据此推断所有设备或其他 llama.cpp 版本的表现。
