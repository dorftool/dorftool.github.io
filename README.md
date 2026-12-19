# DorfTool · 筑梦颂助手

Dorfromantik 的 Windows 桌面辅助插件。当前稳定版 **PerfectSlotOnly 1.3.24.2 / V9.4**，不是在线游戏或网页版计算器。

[使用说明](https://dorftool.github.io/) · [问题反馈](https://github.com/dorftool/dorftool.github.io/issues)

## 下载安装（Windows x64）

[下载解压即用版 ZIP · 82.7 MiB](https://github.com/dorftool/dorftool.github.io/releases/download/v1.3.24.2/DorfTool-Portable-win-x64.zip) · [版本说明与 SHA-256](https://github.com/dorftool/dorftool.github.io/releases/tag/v1.3.24.2)

1. 退出游戏并备份存档。Steam 库中右键《筑梦颂》→ 管理 → 浏览本地文件。
2. 解压 ZIP **里面的全部内容**到这里。确认 `BepInEx` 和 `Dorfromantik.exe` 同级。如果已有模组或同名文件，请先备份并移走冲突文件，避免混装。
3. 进入对局后按 **G** 打开辅助，等面板显示“区域任务”。先用 **V** 预览，确认方向后再按 **F8** 切换自动落子。自动落子会实际改变当前存档。F9 连局也会自动开始新一局。

| 键 | 操作 |
| --- | --- |
| G | 开关辅助 |
| V | 定位并预览推荐 |
| F7 | 详细、精简、隐藏面板 |
| F8 | 开关自动落子 |
| F9 | 失败后自动再开 / 取消倒计时 |
| F10 | 切换策略，默认 V9.4 区域任务 |

**等效手牌** = 当前余牌 + 已知任务与待封旗子在未来 50 手内的估计奖励。这是统计估计，不是保证还会抽到的牌数。表格的完成、已封、失败只累计本次载入之后的事件。推荐耗时不含全部动画和等待时间。

<a id="troubleshooting"></a>
## 排查与卸载

便携包已经包含 BepInEx 5.4.22、独立 Python 3.13.15、NumPy 2.4.1 和推理模型。请下载上方的整合包，而不是 GitHub 自动生成的 Source code。

若未出现面板或显示“备用”，查看 `BepInEx\LogOutput.log`。如需单独检查推理进程，可在游戏目录打开 PowerShell 运行以下命令，看到 `READY 93-panel971-` 后按 Ctrl+C 退出：

```powershell
.\BepInEx\PerfectSlotOnlyLogs\runtime\python.exe -I -B -u .\BepInEx\PerfectSlotOnlyLogs\panel971\worker93.py
```

对局记录在 `BepInEx\PerfectSlotOnlyLogs`，分享前请检查个人信息。退出游戏，移走 `BepInEx\plugins\PerfectSlotOnly.dll` 即可停用。完整卸载请按 ZIP 清单只移除本包新增文件并恢复备份，保留日志和其他模组。

## 开发者：从源码安装（与便携版二选一）

1. 准备 Windows x64、Steam 版 Dorfromantik、BepInEx 5（Unity Mono x64）、Python 3.13 x64（包含 pip、venv）。先启动一次游戏确认 BepInEx 已加载，然后退出游戏。
2. [下载并解压项目](https://github.com/dorftool/dorftool.github.io/archive/refs/heads/main.zip)，或克隆本仓库。安装前备份存档。不要直接覆盖已有的插件与模型。
3. 在解压目录打开 PowerShell，把路径改成包含 Dorfromantik.exe 的文件夹：

```powershell
.\install.ps1 -GameDir 'D:\SteamLibrary\steamapps\common\Dorfromantik'
```

可用 `-Python '路径\python.exe'` 指定解释器。首次构建会从 NuGet 获取 Roslyn 4.8.0，或传入 `-CompilerPath` 指向本地 csc.exe。脚本在游戏目录创建独立虚拟环境，从 Python 包索引安装 NumPy；无需 PyTorch 或 CUDA。脚本只适用于全新安装，遇到已有目录会停止。若安装中断，请先检查并移走本次创建的残留目录。

源码版排查时，将上方命令中的 `runtime\python.exe` 换成 `.venv\Scripts\python.exe`。

- `plugin/`：C# 插件源码，单独编译可用 `plugin\build.ps1 -GameDir <游戏目录>`。仅编译 DLL 不会自动安装模型。
- `worker/`：本机 Python 推理代码、权重、概率表与估值统计。与游戏插件通过标准输入输出通信。仅保留推理所需的部分历史模块，不提供原始游戏资源、私人对局或完整训练环境。
- `models/`：本地备用网络及启动所需模型。部分旧策略保留内部版本标记。
- `docs/`：静态说明页，无须 npm 或后端。

## 来源

本插件基于 [zr-gao/Dorfromantik_PerfectSlotOnly](https://github.com/zr-gao/Dorfromantik_PerfectSlotOnly) 的工作继续开发。DorfTool 是非官方工具，与游戏开发商无隶属关系。仓库保留旧站的 LICENSE；它不替代上游项目、游戏或第三方依赖自身的权利声明。
