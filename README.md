# DeepSeek Spend Widget

一个面向 Windows 桌面的轻量 DeepSeek 用量小组件。主界面横向展示当前余额、今日花费、本月花费和今日总 Token；点击 Token 区域会展开横向气泡，分别显示今日输入、输出和总 Token。

## 运行环境

- Windows 10 或 Windows 11 x64
- Microsoft Edge WebView2 Evergreen Runtime
- 发布包为 self-contained，无需另装 .NET Runtime

## 首次使用

1. 运行 `DeepSeekSpendWidget.exe`，在系统托盘找到小组件图标。
2. 右键托盘图标，选择“登录/重新登录 DeepSeek”，在内置 WebView2 窗口完成登录。
3. 在该窗口打开 DeepSeek usage 页面，然后选择托盘菜单“立即刷新”。

小组件正常情况下每分钟刷新一次。网络或接口暂时失败时会继续显示最近一次成功缓存的数据，并在后台按退避策略重试。

## 托盘菜单

- **显示/隐藏小组件**：切换桌面小组件可见状态；双击托盘图标也可切换。
- **立即刷新**：立即读取最新用量。
- **始终置顶**：切换小组件的桌面层级。
- **开机自动启动**：启用或关闭当前用户的开机启动。
- **登录/重新登录 DeepSeek**：打开登录窗口或重新登录。
- **清除本地登录态**：清除 WebView2 profile 中的本地登录数据，之后需要重新登录。
- **退出**：停止刷新并完全退出程序；关闭小组件窗口本身只会隐藏窗口。

## 隐私与本地数据

登录凭据只由 WebView2 profile 管理。SQLite 本地库只保存余额、花费、Token 汇总、观测时间以及显示位置等设置，不保存 Cookie、Authorization、访问令牌、请求头或原始接口响应。需要移除登录信息时，请使用托盘菜单“清除本地登录态”；结束程序请使用“退出”。

## 开发与发布

需要 .NET SDK 10.0.100 或 `global.json` 允许的兼容 feature band。在仓库根目录运行：

```powershell
dotnet restore DeepSeekSpendWidget.sln
dotnet build DeepSeekSpendWidget.sln -c Release --no-restore
dotnet test DeepSeekSpendWidget.sln -c Release --no-build
pwsh -File scripts\publish.ps1
```

默认发布产物位于 `artifacts\publish\win-x64`。也可以指定目录：

```powershell
pwsh -File scripts\publish.ps1 -OutputPath C:\temp\DeepSeekSpendWidget
```

## 当前限制

- 这是个人实验项目，依赖 DeepSeek 内部页面与接口行为；上游变化可能导致读取暂时不可用。
- 仅支持 Windows x64。
- 当前只展示最新汇总，不提供趋势图或用量明细。
