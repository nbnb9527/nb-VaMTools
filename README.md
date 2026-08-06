# nb-VaMTools

VaM (Virt-A-Mate) 插件辅助工具集。

## 工具列表

### AudioExtractor
从视频中提取音频的命令行工具，用于 FunTimelineLite / FunSequencer 等插件的音频提取功能。

**用法：**
```
AudioExtractor.exe <视频文件路径> <输出目录>
```

### PlayerBridge
PotPlayer 远程控制桥接程序，通过 TCP 协议与 VaM 插件通信，控制 PotPlayer 播放/暂停/跳转等操作。

**TCP 端口：** 9876（默认）

**支持命令：**
- `PLAY` / `PAUSE` / `NEXT` / `PREV` — 播放控制
- `SEEK<ms>` — 跳转到指定毫秒
- `POSITION` — 获取当前播放位置
- `FILENAME` — 获取当前播放文件名
- `OPEN<file>` — 打开指定视频文件
- `QUIT` — 退出程序

## 编译

需要 Windows + .NET Framework 4.0+。

**方法一：使用批处理**
```
cd AudioExtractor
genaudioexe.bat

cd PlayerBridge
genbridgeexe.bat
```

**方法二：手动编译**
```
C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe /nologo /optimize /out:AudioExtractor.exe AudioExtractor.cs
C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe /nologo /optimize /out:PlayerBridge.exe PlayerBridge.cs
```

## 自动构建

GitHub Actions 会在每次 push 时自动编译，可在 Actions 页面下载编译好的 exe 文件。

## 许可

仅供学习交流使用。
