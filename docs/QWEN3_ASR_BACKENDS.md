# 截屏释义的推理后端选择

2026-12-27 · Windows 11 x64 · Ryzen 9 9950X · RX 7900 XT 与 RX 6650 XT · [本轮测量值](performance/qwen3-asr-backends-2026-12-27.json) · [前一轮的语料和计分方法](QWEN3_ASR_GGUF_EVALUATION.md)

**建议保留 llama.cpp，默认提供 Vulkan 和 CPU，给 AMD 用户提供按需启用的 ROCm。** 在这台机器上，ROCm 能缩短连续 Q4 听写和小图翻译的时间。只听写一句时，Vulkan 更快出结果，占用的显存也更少。OpenVINO 在 CPU 上的速度与 GGUF Q4 接近，暂时不值得随包再带一套引擎和权重。

## 先看等待时间

Qwen3-ASR 0.6B，同一批 120 段真人录音。下表给出完整一轮的平均请求用时和所选显卡的进程峰值。首句为启动新进程到一段 5.22 秒录音完成转写的中位数，每项测三次，未重置系统文件和着色器缓存。中文 CER、英文 WER 均为错误率，越低越好。

| 设备 | 引擎与计算后端 | 模型 | 首句 s | 平均 ms | 峰值显存 MiB | 中文 CER | 英文 WER |
|---|---|---|---:|---:|---:|---:|---:|
| 7900 XT | llama.cpp Vulkan | Q4 | 1.39 | 105.5 | 1162 | 4.20% | 5.89% |
| 7900 XT | llama.cpp ROCm | Q4 | 2.12 | 97.1 | 1397 | 3.96% | 5.89% |
| 7900 XT | llama.cpp Vulkan | Q8 | 1.72 | 111.5 | 1393 | 4.20% | 5.43% |
| 7900 XT | llama.cpp ROCm | Q8 | 2.68 | 123.9 | 1628 | 4.11% | 5.20% |
| 6650 XT | llama.cpp Vulkan | Q4 | 1.56 | 253.5 | 1036 | 4.06% | 5.66% |
| 6650 XT | llama.cpp ROCm | Q4 | 2.16 | 196.1 | 1363 | 4.06% | 5.89% |
| 6650 XT | llama.cpp Vulkan | Q8 | 1.88 | 290.5 | 1266 | 4.20% | 5.66% |
| 6650 XT | llama.cpp ROCm | Q8 | 2.69 | 227.9 | 1594 | 4.25% | 5.43% |
| CPU | llama.cpp | Q4 | 1.52 | 531.7 | 0 | 4.25% | 5.77% |
| CPU | OpenVINO GenAI | INT8 | 3.76 | 524.1 | 0 | 4.40% | 4.85% |

- 7900 XT 上 ROCm Q4 平均每段省 8.4 ms，但从启动到第一句完成多等约 0.73 s。频繁启停更适合 Vulkan。多次连续听写时，应先测试按需保留已加载的模型能否减少等待，同时在空闲时释放资源。
- 6650 XT 的 Vulkan Q4 在[前一轮](performance/qwen3-asr-2026-12-27.json)为 187.5 ms，本轮为 253.5 ms。机器负载、频率等未固定，原因未确定，不能承诺 ROCm 在其他会话也有相同收益。
- 中文共 2,046 字，英文共 866 词。7900 XT 两种 Q4 路径的中文编辑数只差 5，英文编辑数相同。OpenVINO 相对 CPU Q4 英文少 8 次编辑，中文多 3 次。按录音配对自助抽样，OpenVINO 英文 WER 差的 95% 区间为 −2.36 至 +0.25 个百分点。样本不足以选出识别质量稳定更高的后端。
- OpenVINO 测试使用 Python 绑定，首句包含 Python 进程启动和库导入。实测进程峰值工作集 2,290 MiB，llama.cpp CPU Q4 为 1,268 MiB。模型权重、量化方式和前端有差异，CPU 数据对比的是两种部署组合。
- 表中显存属于 120 段主测试。启动复测曾观察到更高用量，例如 7900 XT 的 ROCm Q8 在启动复测中达到 1,778 MiB。双卡机器上另一张卡还有约 141–149 MiB 的 ROCm 开销或 9–33 MiB 的 Vulkan 开销。显存紧张时，应留出桌面、翻译模型和临时缓冲余量。

## 调换测试顺序

主轮先测 ROCm 后测 Vulkan。取相同的前 60 段，另启进程改成先测 Vulkan，录音顺序不变。单位为毫秒，箭头左侧为主轮中匹配的 60 段，右侧为复测。复测样本不增加独立语料数。

| 设备与模型 | Vulkan | ROCm |
|---|---:|---:|
| 7900 XT · Q4 | 106.9 → 110.2 | 97.8 → 107.6 |
| 7900 XT · Q8 | 112.6 → 120.2 | 131.5 → 125.4 |
| 6650 XT · Q4 | 270.3 → 257.0 | 198.0 → 204.5 |
| 6650 XT · Q8 | 280.9 → 270.7 | 231.5 → 230.6 |

## 翻译也测了一遍

本机 Qwen3.5 2B Q4_K_M 与 F16 图像编码器，8,192 上下文，禁用思考，单并发。使用程序生成的 640 × 180 英文与编号卡片。每种组合两轮，每轮预热 3 张后测 12 张，第二轮对调运行顺序。每轮输出均为 108 个 token，未使用提示缓存。96 次检查均保留了指定地名和编号。这里只检查短图请求是否正常，不能代表长文或复杂截图的翻译质量。

| 设备 | Vulkan 两轮均值 ms | ROCm 两轮均值 ms | Vulkan / ROCm 显存 MiB |
|---|---:|---:|---:|
| 7900 XT | 118.1 / 116.6 | 107.5 / 103.7 | 2165 / 2326 |
| 6650 XT | 345.6 / 349.6 | 271.8 / 275.0 | 2097 / 2287 |

## 部署代价与边界

[llama.cpp b12977](https://github.com/ggml-org/llama.cpp/blob/b12977/docs/build.md#hip) 的 Windows ROCm 压缩包单独运行时未列出显卡。本机检查显示 ggml-hip.dll 需要 hipblas.dll，压缩包未提供该文件，与[上游的 Windows 安装说明](https://github.com/ggml-org/llama.cpp/discussions/27047)一致。仅在独立测试进程加入 AMD 的 [ROCm 10.0.0 库](https://stable.repo.amd.com/rocm/core/whl-next/rocm-sdk-libraries/)、[gfx1100](https://stable.repo.amd.com/rocm/core/whl-next/rocm-sdk-device-gfx1100/) 和 [gfx1032](https://stable.repo.amd.com/rocm/core/whl-next/rocm-sdk-device-gfx1032/) 设备包后，两个 GPU 均成功推理。此次双卡环境的四份完整下载合计约 642 MiB，不代表精简包或单卡机器的必需下载量。当前应用的自动选卡应以实际加载、设备枚举和推理成功为准。

[OpenVINO 的 Qwen3-ASR 模型](https://huggingface.co/OpenVINO/Qwen3-ASR-0.6B-int8-ov)使用 GenAI 2026.5.1.0、CPU 延迟优先、4 线程，最大输出 256。两张 AMD 卡均可被枚举，但两次单卡初始化检查都在 OpenCL 编译阶段失败，未给出这条路径的 GPU 跑分。未调整系统驱动。GGUF 均使用 4 个线程与 4 个批处理线程、Q8_0 音频编码器、2,048 上下文、独立本机服务和单并发。Q4 指 Q4_K_M，Q8 指 Q8_0。

[Qwen 官方](https://github.com/QwenLM/Qwen3-ASR#vllm-backend)提供 vLLM 流式推理方案。[vLLM 文档](https://docs.vllm.ai/en/stable/getting_started/installation/gpu/)说明 Windows 没有原生支持。若以后有独立的 Linux 多用户服务需求，再评估吞吐与并发收益。本轮未评测 vLLM、CUDA、低端 CPU、集显或 NPU。没有切换已安装应用的后端或更改用户模型和配置。
