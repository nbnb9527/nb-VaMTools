# nb-VaMTools

VaM (Virt-A-Mate) 插件辅助工具集。

Helper tools for VaM plugins.

---

## 工具列表 / Tools

### AudioExtractor — 音频提取启动器

从视频中提取音频的启动器程序，支持 3 种提取模式。FunSequencer 插件通过批处理调用此工具。

**双击打开 UI** 可配置提取模式和参数，配置保存到 `AudioExtractor.json`。

| 模式 | 说明 | 输出 |
|------|------|------|
| 1 - Audio Only | FFmpeg 提取原始音频 | `seg.wav` |
| 2 - Vocals + Background | Demucs 分离人声/背景 | `seg_people.wav`, `seg_background.wav` |
| 3 - Role-Separated | 分角色提取（需 Python） | `seg_male.wav`, `seg_female.wav`, `seg_background.wav` |

**CLI 用法：**
```
AudioExtractor.exe <video> <start_ms> <end_ms> <output.wav> [--mode N] [--hf_token T]
```

- 不传 `--mode` 时从 `AudioExtractor.json` 读取默认模式
- 模式 2/3 需要配置 Python 脚本路径（通过 UI 设置）

**编译：**
```
cd AudioExtractor
genaudioexe.bat
```

---

### PY_AudioRoleExtractor — AI 分角色音频提取 (Python)

使用 AI 模型从视频中提取男声、女声和背景音，输出与原始视频时间轴同步的 WAV 文件。

**功能：**
- 自动识别男声/女声（固定 2 人场景）
- Demucs 人声/背景分离
- pyannote 说话人分离
- librosa 音高分析判定性别
- GPU 加速（有 NVIDIA 显卡时自动启用）

**安装：**
```
cd PY_AudioRoleExtractor
setup.bat
```

**前提条件：**
- Python 3.9+
- FFmpeg（需加入 PATH）
- HuggingFace 账号 + Token（免费）
- 需接受以下模型协议：
  - https://huggingface.co/pyannote/speaker-diarization-3.1
  - https://huggingface.co/pyannote/segmentation
  - https://huggingface.co/pyannote/speaker-diarization-community-1

**用法：**
```
run.bat video.mp4 0 60000 ./output segment1 --hf_token hf_xxxxx
```

详细说明见 [PY_AudioRoleExtractor/README.md](PY_AudioRoleExtractor/README.md)

---

### PlayerBridge — PotPlayer 桥接控制器

PotPlayer 远程控制桥接程序，通过 TCP 协议与 VaM 插件通信。

**TCP 端口：** 9876（默认）

**支持命令：**

| 命令 | 说明 |
|------|------|
| `PLAY` / `PAUSE` | 播放/暂停 |
| `NEXT` / `PREV` | 下一个/上一个文件 |
| `SEEK<ms>` | 跳转到指定毫秒 |
| `POSITION` | 获取当前播放位置 |
| `FILENAME` | 获取当前播放文件名 |
| `OPEN<file>` | 打开指定视频文件 |
| `QUIT` | 退出程序 |

**编译：**
```
cd PlayerBridge
genbridgeexe.bat
```

---

## 自动构建 / CI

GitHub Actions 会在每次 push 时自动编译 AudioExtractor 和 PlayerBridge，可在 Actions 页面下载。

---

## 许可 / License

仅供学习交流使用。For educational and personal use only.
