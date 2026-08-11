# AudioRoleExtractor

从视频中提取男声、女声和背景音，输出 3 个与原始视频时间轴完全同步的 WAV 文件。

## 功能特点

- **分角色提取**：自动识别男声和女声（固定 2 人场景）
- **时间轴同步**：提取的音频保持原始时间位置，非目标部分为静音
- **背景分离**：同时提取背景音乐/音效
- **GPU 加速**：有 NVIDIA 显卡时自动使用 GPU 加速

## 输出文件

| 文件 | 说明 |
|------|------|
| `*_male.wav` | 男声（女声部分为静音） |
| `*_female.wav` | 女声（男声部分为静音） |
| `*_background.wav` | 背景音（无人声） |

## 安装

### 前提条件

- Windows 10/11
- Python 3.9+（安装时勾选 "Add Python to PATH"）
- FFmpeg（需加入 PATH 环境变量）
- NVIDIA 显卡（可选，用于 GPU 加速）

### 安装步骤

1. 运行 `setup.bat` 安装所有依赖

2. 注册 HuggingFace 账号（免费）：
   - 访问 https://huggingface.co/join 注册

3. 接受模型协议（免费，三个都要）：
   - https://huggingface.co/pyannote/speaker-diarization-3.1
   - https://huggingface.co/pyannote/segmentation
   - https://huggingface.co/pyannote/speaker-diarization-community-1

4. 创建访问令牌：
   - https://huggingface.co/settings/tokens
   - 点击 "New token" → 选择 "Read" 权限

## 使用方法

### 基本用法

```bat
run.bat video.mp4 0 60000 ./output segment1 --hf_token hf_xxxxx
```

参数说明：
- `video.mp4` — 视频文件路径
- `0` — 起始时间（毫秒）
- `60000` — 结束时间（毫秒）
- `./output` — 输出目录
- `segment1` — Segment 名称，作为输出文件前缀

输出文件：`segment1_male.wav`、`segment1_female.wav`、`segment1_background.wav`

### 强制使用 CPU

```bat
run.bat video.mp4 0 60000 ./output segment1 --device cpu --hf_token hf_xxxxx
```

### 调整性别判定阈值

默认 F0 阈值为 180 Hz。如果性别分类不准确，可调整：

```bat
run.bat video.mp4 0 60000 ./output segment1 --f0_threshold 160 --hf_token hf_xxxxx
```

- 降低阈值 → 更多人声被判定为男声
- 升高阈值 → 更多人声被判定为女声

### 环境变量方式设置 Token

避免每次输入 token：

```bat
set HF_TOKEN=hf_xxxxx
run.bat video.mp4 0 60000 ./output segment1
```

## 性能参考

| 视频时长 | GPU (RTX 3060) | CPU (i7-12700) |
|----------|----------------|-----------------|
| 1 分钟   | ~15 秒         | ~2 分钟         |
| 5 分钟   | ~45 秒         | ~8 分钟         |
| 10 分钟  | ~90 秒         | ~15 分钟        |

首次运行需下载 AI 模型（约 1-2 GB），后续运行无需重复下载。

## 技术原理

```
视频 → FFmpeg 提取音频
     → Demucs (htdemucs) 分离人声/背景
     → pyannote.audio 说话人分离 (num_speakers=2)
     → librosa 音高分析 (F0) 判定性别
     → 生成 3 个 WAV 输出
```

## 与 AudioExtractor 的关系

- `AudioExtractor`：简单的 FFmpeg 音频提取，按时间段提取完整音轨
- `AudioRoleExtractor`：AI 驱动的分角色提取，按性别分离音轨

两者独立使用，互不影响。

## 故障排除

**Q: "FFmpeg not found"**
A: 安装 FFmpeg 并添加到 PATH。下载: https://ffmpeg.org/download.html

**Q: "HuggingFace token required"**
A: 需要 HuggingFace 账号和 token。参见安装步骤。

**Q: 性别分类不准确**
A: 尝试调整 `--f0_threshold` 参数。程序运行时会显示每个说话人的中位 F0 值，可参考调整。

**Q: 内存不足 (OOM)**
A: 使用 `--device cpu` 模式，或减少 `--end_ms` 缩短处理时长。
