# Rabbit House · 保登心爱桌宠

心爱会在桌面上散步、趴下休息，也会在你靠近时从屏幕边缘探头。点一下她的头，或在「互动与点心」里送一杯热咖啡，看看她的反应。

**[下载 Windows x64 离线版](https://github.com/ZDMW5147/RabbitHouse-Cocoa/releases/download/v0.2.20/RabbitHouse-Cocoa-v0.2.20-Windows-x64.7z)**　·　[下载 45 秒演示视频](https://github.com/ZDMW5147/RabbitHouse-Cocoa/releases/download/v0.2.20/RabbitHouse-Cocoa-v0.2.20-Demo.mp4)　·　[所有版本](https://github.com/ZDMW5147/RabbitHouse-Cocoa/releases)　·　[使用说明](docs/GUIDE.md)

[![保登心爱桌宠 v0.2.20，13 套服装、专属动作与桌面互动](docs/cover.jpg)](https://github.com/ZDMW5147/RabbitHouse-Cocoa/releases/tag/v0.2.20)

## 开始陪伴

1. 下载上方的 `.7z` 离线包，在 Windows x64 上完整解压。包内已包含 .NET 10 桌面运行库。
2. 保留 `runtime` 和 `docs` 文件夹，双击第一层的 `Cocoa.Desktop.exe`。首次启动会打开设置。
3. 单击托盘图标重新打开设置。找不到心爱时，右键托盘图标，选择「找回心爱」。

升级前请先从托盘退出旧版，再从新目录启动。默认设置保存在 `%LOCALAPPDATA%\RabbitHouse\Cocoa\settings.json`。需要将设置保存在程序目录时，可以使用 `Cocoa.Desktop.exe --portable`。

## 可以试试

| 想做什么 | 操作 |
| --- | --- |
| 摸摸头 | 按住头部轻轻移动鼠标，或单击头部看她的表情 |
| 移动心爱 | 拖动衣服区域，在左、右或下边缘松手，再把光标移到她身上 |
| 切换 13 套服装 | 打开「外观与运行」，点选站姿图卡。当前动作、大小和位置会保留 |
| 试播专属动作 | 在「动作图鉴」中试试 Rabbit House 的手摇研磨咖啡、圣诞装的包装礼盒和魔法学院的研究魔法阵 |
| 安静工作 | 在「陪伴日常」选择安静陪伴，按需调整活动频率、对话气泡和全屏隐藏 |

日常活动由本地行为引擎驱动。桌宠可离线运行，不截取屏幕，也不上传桌面内容、鼠标位置或互动记录。演示视频取自发布版窗口实录，背景、指针和音乐为后期制作。

## 从源码构建

在 Windows x64 上安装 .NET 10 SDK 和 MinGW-w64 x64，将 `dotnet.exe`、`gcc.exe`、`windres.exe` 加入 PATH。在项目根目录用 PowerShell 7 运行以下命令。首次还原依赖需要访问 NuGet。

```powershell
.\scripts\build.ps1
dotnet run --project tests/Cocoa.Tests/Cocoa.Tests.csproj -- artifacts/qa/v0.2.20/core-tests.json
```

构建结果位于 `release\RabbitHouse-Cocoa-v0.2.20\`。仓库包含构建所需的运行素材、配置、启动器、桌宠、设置界面和测试代码。原画草稿、个人配置和本地测试缓存未纳入版本管理。

- [操作说明与已知限制](docs/GUIDE.md)
- [验证记录](docs/TESTING.md)
- [反馈问题](https://github.com/ZDMW5147/RabbitHouse-Cocoa/issues)

## 关于作品

作者为 ZDMW5147。本项目是《请问您今天要来点兔子吗？》的个人同人作品，与原作官方无关联。角色及相关权利归原权利方所有。部分逐帧美术素材使用图像生成工具制作。
