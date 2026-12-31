# CloudDrive Player

CloudDrive Player 是一个 Windows 优先的 WPF 云端音乐播放器 MVP，面向 CloudDrive2 的标准 WebDAV 服务。应用只扫描用户配置的 WebDAV 曲库根目录，过滤受支持的音频扩展名和同名 `.lrc` 歌词，并通过 HTTP Range 请求读取有限音频头部和转发播放流。

## 当前版本

当前工作版本为 `0.1.7`（待发布）。公开仓库、Windows 自包含安装包和 GitHub Release 位于：

- 仓库：https://github.com/ml-308/CloudDrivePlayer
- Release：https://github.com/ml-308/CloudDrivePlayer/releases/latest

安装包未签名，Windows SmartScreen 可能显示“未知发布者”提示。安装程序默认安装到当前用户的 `%LOCALAPPDATA%\Programs\CloudDrive Player`，不需要管理员权限。

## 已实现功能

- v0.1.7 起提供 CloudDrive Player 自定义 ICO 图标，应用与安装器统一使用；设置支持四种强调色。

- 标准 WebDAV `PROPFIND Depth: 1` 扫描，扫描范围严格限制在配置的根目录及其子目录。
- 支持 `.mp3`、`.flac`、`.m4a`、`.aac`、`.wav`、`.ogg`、`.opus`，以及同目录同基名的 `.lrc` 文件。
- 使用 `Range: bytes=0-262143` 读取音频头部；MP3 另以 `bytes=size-128-size-1` 读取 ID3v1 尾部。不会为了元数据下载完整音频。
- 根据大小、ETag 和 Last-Modified 做增量扫描缓存；命中缓存不重复读取音频。
- 支持 MP3 ID3v2/ID3v1 文本（ID3v1 仅额外 Range 读取固定 128 字节尾部）、FLAC STREAMINFO/Vorbis Comment/PICTURE、M4A `covr`、WAV 技术字段，以及 LRC 时间轴解析。元数据只从有界窗口读取；封面按大小上限存入内容哈希缓存。窗口之外的晚到标签不会被发现，缓存丢失需显式刷新。
- 使用 Windows DPAPI 保护 WebDAV 密码，密码不会写入 JSON 设置文件。
- 通过生命周期安全的 WPF 输出适配器和本地 `127.0.0.1` 私有 loopback Range proxy 将远端音频交给 `MediaPlayer` 播放；可选的独立输出监听默认关闭并使用不透明曲目授权地址。
- 支持搜索、收藏、最近播放、专辑/文件夹排序、播放队列操作、歌词显示和手动选择 LRC；WebDAV 百分号编码的 UTF-8 中文文件名会正确显示并匹配同名歌词。
- 设置页支持中文和 English 切换，语言会持久化到本地设置。
- WebDAV 曲库根目录支持远端目录浏览和选择；本地数据库、缓存、日志、临时文件、封面、歌词、流缓冲、更新清单和凭据路径支持使用原生选择器逐项自定义。
- 设置页可选择统一存储根目录，一次性为上述九项数据生成目标路径，也可继续逐项调整。保存时先预检目标目录写权限与目标卷可用空间，再通过迁移批次复制、SHA-256 校验，并在所有副本准备成功后原子替换设置；失败时回滚新副本，不覆盖已有目标。迁移前会在进程内串行化曲库操作并截断 SQLite WAL，再复制主数据库；设置页只在扫描空闲时打开。当前没有跨进程锁或持久迁移 journal：进程崩溃可能留下孤立的 staging/目标副本，旧源数据会保留，需由用户检查/清理并重新启动验证。SQLite 表仍由 `CREATE TABLE IF NOT EXISTS` 延迟创建，尚无 `user_version`/schema 版本迁移框架；新增 JSON 曲目字段可保持兼容，但未来 SQL 结构变更需先提供显式版本迁移。
- 更新检查无需填写 URL：留空时自动检查 CloudDrive Player 官方 GitHub Release；也可在设置中选填自定义 HTTPS 更新清单地址。主界面按钮可立即检查，自动检查沿用相同来源。只显示更新提示，不会静默下载或安装可执行文件。

## 重要限制

- 播放能力依赖当前 Windows Media Foundation 编解码器。MP3 和 WAV 是最可靠的基础格式；FLAC、M4A/AAC、OGG/Opus 是否可播放取决于系统组件。当前 MVP 没有捆绑 LibVLCSharp 或其他第三方解码器。
- WPF 通过 Core 播放接口使用 Windows Media Foundation，并在支持的系统发布原生 SMTC 状态和媒体键命令。封面使用本地缓存；媒体键/Quick Settings 未进行实体硬件验证。Windows SDK 投影需从配置的 NuGet 源或缓存恢复。
- 浅色、深色、跟随系统和 Windows 高对比度使用共享语义色板；本地缓存封面仅在文字/轮廓对比度达标时提供强调色，否则回退默认色，不会在线抓取元数据。
- 切歌或关闭时取消旧的打开和歌词任务；WebDAV 有界分块提供有限重试，并可在播放失败后手动重试。
- Core 项目使用系统 `winsqlite3.dll` 和 Windows DPAPI，因此应用和曲库存储仅支持 Windows。
- 更新策略要求 SemVer（数字 prerelease 标识不可有前导零）、HTTPS（拒绝 userinfo/非默认端口）、非空 changelog、有效且不晚于当前时间的发布日期、有效最低支持版本和 SHA-256 语法；只有更新版本且当前版本满足最低支持版本时才提示。官方来源还严格校验稳定 release、精确 GitHub 发布页及 x64 安装包地址和 GitHub asset digest。自动检查延迟并按间隔节流，网络/清单错误静默；支持忽略版本或 24 小时后提醒，手动检查错误会显示。不会下载、校验本地安装包哈希/签名或执行安装包；自定义清单 SHA-256 目前仅校验格式，未实现签名清单。

## 环境要求

- Windows 10 或更高版本。
- .NET 8 Windows Desktop Runtime；GitHub Release 的自包含安装包不需要单独安装 .NET Runtime。
- CloudDrive2 已启用标准 WebDAV，并允许 `PROPFIND`（Depth 1）和带 Range 的 `GET`。

## 使用方法

1. 安装并启动 CloudDrive Player。
2. 点击左侧 **设置**，在 **WebDAV connection** 中填写服务器地址、曲库根目录、用户名和密码。
3. 服务器地址应填写 CloudDrive2 显示的完整 WebDAV endpoint，例如 `https://your-cloud.example/dav/`。不要把用户名或密码放进 URL。
4. 点击曲库根目录右侧的 **浏览…**，通过 WebDAV 目录浏览器双击进入目录并选择当前目录作为扫描根目录。该选择器只使用标准 `PROPFIND`，不会调用 CloudDrive2 未公开 API。
5. 点击 **测试连接**，确认 WebDAV 可访问后保存设置。
6. 点击主界面的 **同步**，等待扫描完成；双击歌曲即可开始播放。
7. 在设置页 **Local Storage** 区域的“批量自定义存储位置”中选择一个根目录，可一次性生成数据库、缓存、日志、临时、封面、歌词、流缓冲、更新清单及凭据目标路径；可在保存前继续逐项调整。保存时统一迁移，显示进度并验证文件；目标已存在会拒绝覆盖，失败则保留原设置和源数据。
8. 在设置页顶部选择 **中文** 或 **English**，保存后主界面会使用对应语言。

## 数据和安全

默认数据目录位于 `%LOCALAPPDATA%\CloudDrivePlayer\Data`：

- `library.sqlite3`：SQLite 曲库数据库；运行时可能同时存在 `-wal` 和 `-shm` 文件。
- `cache`：缓存基础目录。
- `logs`：日志目录。
- `temp`：临时目录。
- `covers`：封面缓存目录。
- `lyrics`：歌词缓存目录。
- `streams`：流缓冲目录；当前代理主要直接转发流。
- `update-manifest.json`：更新清单缓存。

凭据文件使用 Windows DPAPI 保护。建议对远端 WebDAV 使用 HTTPS；除非处于可信的本地网络，否则不要使用 HTTP。

## 架构概览

```text
CloudDrivePlayer.App
  MainWindow / SettingsWindow / 播放状态 / 搜索 / 曲目列表 / 歌词视图
  WindowsPlaybackOutput / MediaPlayer <- private loopback Range proxy
  WindowsSystemMediaControls -> native SMTC (不可用时 no-op 回退)
  Windows DPAPI 凭据边界

CloudDrivePlayer.Core
  WebDavClient -> PROPFIND + 有界 Range GET + LRC GET
  LibraryScanner -> 根目录限制、扩展名白名单和增量缓存
  MetadataReader -> MP3 ID3v2/v1、FLAC 标签/封面、M4A covr、WAV 字段读取
  ArtworkCache -> 有大小上限的内容哈希本地封面缓存
  LrcParser / LyricsCache -> 编码检测、时间戳解析和缓存
  LibraryStore -> winsqlite3、WAL 和事务更新
  SettingsStore -> JSON 临时写入和原子替换
  StorageMigrator / StorageMigrationBatch -> 分阶段复制、哈希校验和回滚
  UpdateService -> HTTPS 更新清单校验
  StreamProxy -> 127.0.0.1 随机令牌 Range 流代理
```

## 构建和运行

```powershell
cd CloudDrivePlayer
dotnet restore CloudDrivePlayer.sln
dotnet build CloudDrivePlayer.sln
dotnet run --project CloudDrivePlayer.App
```

运行离线测试：

```powershell
dotnet run --project CloudDrivePlayer.Tests --no-build
```

在无法访问 NuGet 的环境中，测试项目没有第三方包，也可以使用：

```powershell
dotnet restore CloudDrivePlayer.Tests/CloudDrivePlayer.Tests.csproj --ignore-failed-sources
dotnet run --project CloudDrivePlayer.Tests
```

## GitHub Actions 发布

`.github/workflows/release.yml` 会在推送到 `main` 或 Pull Request 时恢复、构建并运行离线测试。推送稳定语义版本 tag（例如 `v0.1.6`）时，工作流会：

1. 在 Windows runner 上重新构建并运行测试。
2. 发布自包含 `win-x64` 应用。
3. 安装 Inno Setup 并生成 Setup EXE。
4. 生成 `SHA256SUMS.txt`。
5. 创建 GitHub Release 并上传安装包和校验和文件。

手动发布示例：

```powershell
git tag -a v0.1.7 -m "CloudDrive Player 0.1.7"
git push origin v0.1.7
```

## 播放与可选本机输出

内置后端为 Windows Media Foundation，具体格式支持取决于系统。选中曲目后按 Enter 或双击播放，Ctrl+F 聚焦搜索，Shift+F10 打开曲目菜单。循环依次切换关闭、列表和单曲，随机模式优先播放当前队列的未播曲目。按 Escape 可取消打开；播放失败后可按播放重试。系统支持时，播放器会发布媒体控制状态，封面来自本地缓存，不下载远程图片。

播放器按需启用仅限回环的临时 Range 端口，为 Windows 解码器提供可定位的 URL；停止或切换曲目后关闭。独立的「设置 → 播放与输出」功能默认关闭。启用后可配置端口（0 为自动分配），使用曲目菜单的「复制本机流地址」启动输出。监听仅限 127.0.0.1，保存设置或退出应用时关闭；请勿分享可访问该曲目的本机地址。两种传输均使用有界 WebDAV Range 分块和有限重试。

## 测试覆盖

当前离线测试包括：

- LRC 时间戳排序、重复时间戳、UTF-8/GBK 编码识别。
- SemVer 比较和忽略版本策略。
- 更新 URL、HTTPS、SHA-256 和错误清单校验。
- SQLite 曲库保存、读取和事务替换。
- 存储迁移成功、目标占用保护、设置失败回滚以及提交后的进度回调异常保护。
- Basic Auth HTTPS 约束、错误/重复 Range 拒绝和 WebDAV 根路径边界。
- 超长、分块和截断上游响应的精确流长度校验。
- 本地模拟 WebDAV 扫描：只读取音频和匹配 LRC，不下载完整音频。
- 增量扫描在混合 ETag/Last-Modified 验证器下命中缓存时不重复读取音频；千曲模拟测试确认第二次扫描零音频 GET，忽略 Range 的服务器不会触发整曲读取。
- Range 代理并发启动/释放、重复 Dispose 与释放后拒绝启动；每轮含 128 组竞争操作。
- 静默更新失败、缓存清单和格式错误清单处理。

## 后续路线

1. 增加曲库 schema 版本和大曲库分页索引。
2. 在完成运行时打包审查后加入 LibVLCSharp，保证更完整的格式矩阵。
3. 补充实体媒体键和 Windows 快速设置兼容性验证。
4. 补充实体媒体键与 Windows 快速设置兼容性验证。
5. 增加可取消的逐项路径迁移进度和崩溃恢复 journal。
6. 补充无障碍与视觉回归测试。
