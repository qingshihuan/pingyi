# 本地推理后端与下载来源

更新于 2026-12-13。截屏释义 v0.10.5 继续使用 [llama.cpp v1.1.1](https://github.com/ggml-org/llama.cpp/releases/tag/v1.1.1) 发布说明指向的 [b12977 二进制构建](https://github.com/ggml-org/llama.cpp/releases/tag/b12977)。

## 可以离线使用哪些组件

Windows 和 Ubuntu x64 完全版均内置 CPU 与 Vulkan。安装包、许可证清单和离线备用目录共用 [固定版本文件](../packaging/llama-runtime.json)。其中列出了两个平台共 14 个文件的官方地址、字节数和 SHA-256。模型权重需由用户首次配置时下载，也可使用已有本地 API。文件齐全后，本地识字和翻译无需访问网络。

| 后端 | Windows x64 | Ubuntu x64 |
| --- | --- | --- |
| CPU | 内置 | 内置 |
| Vulkan | 内置 | 内置 |
| CUDA 12 | 12.4 | 12.8 |
| CUDA 13 | 13.5 | 13.5 |
| ROCm | 10.0 | 10.0 |

CUDA 同时校验匹配平台和小版本的 `cudart` 依赖。显卡是否可用以实际驱动和设备检测为准。

## 如何更新

在“设置 → 本地模型管理”选择目标后端，展开“高级设置”，点击“下载或更新后端”。自动模式优先更新已选设备对应的可用后端。程序查询[官方稳定版本](https://api.github.com/repos/ggml-org/llama.cpp/releases/latest)和对应构建，查询失败时明确显示正在使用内置清单。备用下载源只负责传输，校验值来自官方发布记录或固定清单。新包解压后须通过启动检查，GPU 包还要检测到硬件设备。应用模型后会验证识字和翻译能力。

一键配置优先复用已有模型和可用后端。升级应用会刷新内置组件，已单独安装的后端仍优先使用。显式选择 CPU 时不会启动 GPU 后端。选择“自动”且没有指定设备时，GPU 无法通过验证可改用 CPU。

## 验证范围

本次从官方获取并核对了 Windows 和 Ubuntu 的 CPU、Vulkan 压缩包。Windows 实机验证了 CPU 启动、Vulkan 双卡枚举、Qwen3.5 多模态推理及选定显卡的后端升级。CUDA 与 ROCm 仅核对发布元数据和解析规则，未做对应硬件实测。
