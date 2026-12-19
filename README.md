# MyDict 英汉词典

一个免费的 Windows 英汉词典（本地词典完全离线），界面采用 Windows 11 Fluent 风格，并支持联网全文翻译。

## 功能

- **手动查询**：输入英文单词查询，支持输入联想、词形还原（如 running → run），拼错时提示“你是不是要找”。
- **中文反查**：输入中文（如“放弃”）查找对应的英文单词。
- **选词查询**：在任意软件中选中单词，快速按两下 Ctrl 弹出释义。
- **全文翻译**：主窗口输入/粘贴整段中英文互译；选中整句或整段后按两下 Ctrl 弹窗翻译。
  - 默认使用微软免费翻译（Edge 浏览器网页翻译的内部接口，**非官方 API，不保证可用**，失败时不会自动切换到付费引擎）。
  - 可选 DeepSeek AI（`deepseek-flash`，付费，用户在设置中输入自己的 API Key，DPAPI 加密保存在本机）。按接口返回的用量估算费用并支持月预算提示，金额以 DeepSeek 账单为准。
  - 每个服务首次发送全文前都会征求同意，可在设置中撤销；单次最多 5000 字。
- **剪贴板监控**：可开关，复制英文单词后自动弹出释义（不会触发联网翻译）。
- 离线朗读、查询历史、开机自启、跟随系统深浅色主题。

## 下载使用

在 [Releases](../../releases) 页面下载 `MyDict-x.y.z-win-x64.zip`，解压后运行 `MyDict.exe`。

需要安装 [.NET 8 桌面运行时 (x64)](https://dotnet.microsoft.com/download/dotnet/8.0)。

## 从源码构建

需要 .NET 8 SDK。

1. 从 [ECDICT](https://github.com/skywind3000/ECDICT) 下载 `ecdict.csv`，放到 `data_src/` 目录。
2. 生成词典数据库：

   ```
   dotnet run -c Release --project tools/DictBuilder -- data_src/ecdict.csv src/MyDict/Data/dict.db
   ```

3. 运行测试并发布：

   ```
   dotnet test tests/MyDict.Tests
   dotnet publish src/MyDict -c Release -r win-x64 --self-contained false -o dist/MyDict
   ```

## 技术栈

C# / WPF (.NET 8)、[WPF-UI](https://github.com/lepoco/wpfui)、[H.NotifyIcon](https://github.com/HavenDV/H.NotifyIcon)、SQLite。

## 词典数据

[ECDICT](https://github.com/skywind3000/ECDICT)，MIT 许可，见 `src/MyDict/Data/ECDICT-LICENSE.txt`。
