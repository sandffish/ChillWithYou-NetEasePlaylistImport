# NetEase Playlist Import

为《Chill with You Lo-Fi Story》开发的 BepInEx 5 Mod。它在游戏的“播放列表 → 导入”区域新增一个红色“云”按钮，支持粘贴网易云音乐歌单链接导入并播放歌单中的歌曲。

## 快速安装

从 GitHub Releases 下载 NetEasePlaylistImport-v1.1.0.zip，关闭游戏后解压到游戏根目录，使 DLL 位于 BepInEx/plugins/NetEasePlaylistImport 下。需要预先安装 BepInEx 5 x64 Mono，并启动过一次游戏。

也可解压到任意位置，在 PowerShell 执行 ./Install.ps1 -GameDirectory "你的游戏目录"。安装脚本不会安装 BepInEx。

更新时覆盖 Mod DLL，保留原有配置。安装包不包含游戏、BepInEx、歌曲或登录凭证。当前版本 1.1.0，清空功能已完成隔离测试，仍欢迎反馈游戏内兼容性问题。

## 功能

- 在“播放列表 → 导入”右侧新增网易云歌单导入按钮。
- 一键清空全部网易云导入歌曲，并自动备份上一次曲目记录。
- 支持完整歌单链接（`https://music.163.com/playlist?id=...` 或其移动端/分享页形式）与 `163cn.tv` 短链接。
- 导入时按歌单顺序去重，自动写入歌曲标题、歌手、歌单名称与试听标记。
- 播放时按需获取音频地址并在内存中缓存最近播放的歌曲（不把音频文件写入磁盘）。
- 可选导入 30 秒试听片段；未配置 Cookie 时，受保护/VIP 歌曲可能只能试听或不可用。

## 环境要求

- 《Chill with You Lo-Fi Story》（Steam PC 版，Unity Mono 运行时）。
- BepInEx 5（x64，Mono），已验证 5.4.23.x 系列。
- 构建需要 .NET SDK（项目目标框架为 `netstandard2.1`）。

## 工程结构

```text
NetEasePlaylistImport/
├─ NetEasePlaylistImport.csproj
├─ README.md
└─ src/
   ├─ Plugin.cs                   入口、配置项与清理
   ├─ Patches.cs                  Harmony 补丁（播放、卸载、UI 注入等）
   ├─ NetEaseApi.cs               网易云公开接口访问与解析
   ├─ NetEaseLinkParser.cs        歌单链接与短链接解析
   ├─ RemoteAudioService.cs       远程音频下载、缓存与播放接管
   ├─ RemoteTracks.cs             远程歌曲记录与持久化
   ├─ MusicServiceBridge.cs       注入/移除游戏播放列表
   └─ UI/
      ├─ NetEaseUiUtility.cs          动态 UI 工具与字体/图形资源
      ├─ NetEaseImportButtonInjector.cs  导入按钮注入与还原
      └─ NetEaseImportModal.cs     导入弹窗与导入流程
```

## 构建

首次运行游戏并确认游戏根目录已安装 BepInEx 后（`BepInEx\core` 存在），在游戏根目录执行：

```powershell
dotnet build .\NetEasePlaylistImport\NetEasePlaylistImport.csproj -c Release
```

项目默认从游戏目录的 `Chill With You_Data\Managed` 和 `BepInEx\core` 引用依赖。如目录不同，可通过 `-p:GameManagedDir=...` 与 `-p:BepInExDir=...` 指定。

构建产物位于：

```text
NetEasePlaylistImport\bin\Release\NetEasePlaylistImport.dll
```

## 安装与部署

1. 在游戏根目录安装 BepInEx 5（确保根目录存在 `BepInEx\`、`winhttp.dll`、`doorstop_config.ini` 与 `.doorstop_version`）。
2. 创建目录 `BepInEx\plugins\NetEasePlaylistImport\`。
3. 将 `NetEasePlaylistImport.dll` 复制到该目录：

```text
BepInEx\plugins\NetEasePlaylistImport\NetEasePlaylistImport.dll
```

4. 启动游戏，让 BepInEx 加载 Mod（首次启动会生成配置文件）。

## 使用步骤

1. 进入游戏，打开 `播放列表`。
2. 展开 `导入`，点击右侧红色圆形“云”按钮。
3. 粘贴网易云歌单链接（支持完整链接与 `163cn.tv` 短链接），点击 `粘贴` 或直接输入。
4. 点击 `导入歌单`（或按 Enter）。等待提示完成后，新歌曲会出现在播放列表中。
5. 若导入提示当前筛选隐藏了新歌曲，请将筛选切换到“全部”或勾选“本地”。

导入弹窗支持 `Esc` 关闭；导入过程中可点击 `关闭` 取消。

## Cookie 配置（可选）

匿名访问时，公开歌单能获取到部分完整歌曲和部分 30 秒试听歌曲；受保护/VIP/版权受限歌曲可能不可用。若需要完整播放你有权访问的歌曲，可手动配置自己的网易云网页版 Cookie：

1. 用浏览器登录网易云音乐网页版，从已登录请求中复制 Cookie（至少包含 `MUSIC_U=...`，也可以粘贴完整 Cookie 字符串）。
2. 打开配置文件：

```text
BepInEx\config\chill.neteaseplaylist.cfg
```

3. 在 `[Network]` 下填写 `Cookie`，例如：

```ini
[Network]
Cookie = MUSIC_U=你的Cookie值
```

4. 保存并重启游戏后生效。

说明：

- Mod 不会自动登录，也不会索要或收集账号密码；请只在配置中填写 Cookie，不要填写密码。
- 配置的 Cookie 仅随请求发送给网易云音乐官方接口（`music.163.com`），不会发送到其他服务器，也不会写入日志。
- Cookie 等同于登录凭据，请勿分享配置文件；如怀疑泄露，请在网易云音乐中退出登录或修改密码。
- 受保护/VIP 歌曲能否完整播放取决于账号的登录状态与播放/会员权限。

## 其他配置项

配置文件 `BepInEx\config\chill.neteaseplaylist.cfg` 还包含：

| 分组 | 配置项 | 默认值 | 说明 |
| --- | --- | --- | --- |
| `Import` | `IncludeTrial` | `true` | 无完整播放地址时是否导入 30 秒试听片段；设为 `false` 则跳过试听。 |
| `Network` | `RequestTimeoutSeconds` | `15` | 网易云接口与音频请求超时（秒），范围 5–60。 |
| `Playback` | `MaxCachedClips` | `3` | 内存中最多保留的远程音频片段数量，范围 1–8。 |

修改配置后需重启游戏。

## 一键清空网易云歌曲（1.1.0）

打开「播放列表 → 云」，点击左下角「清空网易云（N 首）」。点击后立即移除所有已导入的网易云歌曲，包括其他歌单及当前筛选隐藏的歌曲，同时移除这些歌曲在游戏中的收藏、排序和排除记录。正在播放的网易云歌曲会停止。游戏原声、本地导入和网易云账号中的歌单均保留。清空后可在同一窗口直接导入新链接。

清空前自动保存最近一次曲目记录到 BepInEx/config/NetEasePlaylistImport/state.before-clear.json。若需恢复，退出游戏，先另存当前 state.json，再把备份复制为 state.json，启动游戏。备份不会恢复游戏中的收藏和排除设置。下一次非空清空会替换该备份。

## 数据与删除

- 已导入的网易云歌曲记录保存在 `BepInEx\config\NetEasePlaylistImport\state.json`。
- Mod 不保存音频文件到磁盘；播放时按需联网获取音频地址，并只在内存中缓存少量音频。
- 在游戏播放列表中移除某首远程歌曲时，Mod 会同步删除对应记录和内存缓存。
- 若要彻底清空所有已导入歌曲，请关闭游戏后删除 `BepInEx\config\NetEasePlaylistImport\state.json`。
- 网易云歌曲地址存在时效性；若某首歌暂时无法播放，可重新导入歌单以刷新播放地址。

## 已知限制

- 仅支持网易云音乐官方歌单链接，暂不支持单曲、专辑、电台或第三方镜像链接。
- 无 Cookie 或账号无权限时，部分歌曲只能提供 30 秒试听，部分歌曲没有可用地址。
- 导入过程依赖网络；网络异常、接口限流或歌单非公开时会提示失败。
- 本 Mod 通过 Harmony 修改游戏运行时行为，游戏更新后可能需要适配。

## 卸载

1. 关闭游戏。
2. 删除 `BepInEx\plugins\NetEasePlaylistImport\` 整个文件夹。
3. 可选：删除 `BepInEx\config\chill.neteaseplaylist.cfg` 与 `BepInEx\config\NetEasePlaylistImport\` 以清除配置和歌单记录。
4. 如果游戏根目录没有其他 BepInEx Mod，也可一并删除 `BepInEx\`、`winhttp.dll`、`doorstop_config.ini` 和 `.doorstop_version`。


## 开发构建与发布

将源码文件夹放到游戏根目录下，安装 .NET SDK 后运行 dotnet build -c Release。构建需要本机游戏 Managed 程序集与 BepInEx/core。请勿将这些第三方 DLL 提交到仓库。

Build.ps1 是本项目开发环境的备用 Roslyn 构建脚本，需要宿主 PowerShell 提供 Microsoft.CodeAnalysis，常规开发请使用 .NET SDK。

本仓库只包含 Mod 源码。Releases 提供预编译 Mod DLL 与安装脚本。请勿提交配置、Cookie 或个人歌单记录。
