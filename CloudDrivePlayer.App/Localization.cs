using System.Windows;
using System.Windows.Controls;

namespace CloudDrivePlayer.App;

internal static class Localization
{
    private static readonly (string Chinese, string English)[] Phrases =
    [
        ("音乐库", "LIBRARY"), ("所有音乐", "All music"), ("收藏", "Favorites"), ("最近播放", "Recently played"),
        ("我的空间", "YOUR SPACE"), ("专辑", "Albums"), ("文件夹", "Folders"), ("你的曲库", "YOUR LIBRARY"),
        ("云端曲库", "CLOUD LIBRARY"), ("标题", "TITLE"), ("专辑", "ALBUM"), ("格式", "FORMAT"), ("时长", "DURATION"),
        ("正在播放", "NOW PLAYING"), ("准备流式播放", "READY TO STREAM"), ("正在打开 Range 流", "OPENING RANGE STREAM"),
        ("正在从 WebDAV 流式播放", "STREAMING FROM WEBDAV"), ("Windows Media Foundation 不支持此格式", "UNSUPPORTED BY WINDOWS MEDIA FOUNDATION"),
        ("偏好设置", "PREFERENCES"), ("WebDAV 连接", "WEBDAV CONNECTION"), ("本地存储", "LOCAL STORAGE"),
        ("更新与外观", "UPDATES & APPEARANCE"),
        ("0 首歌曲", "0 tracks"), ("尚未连接", "Not connected"), ("设置", "Settings"), ("连接", "Connect"),
        ("同步", "Sync"), ("搜索歌曲、艺术家、专辑或文件夹", "Search tracks, artists, albums or folders"),
        ("你的音乐，", "Your music,"), ("就在此刻。", "right here, right now."),
        ("你的音乐，\n就在此刻。", "Your music,\nright here, right now."),
        ("连接 CloudDrive2 WebDAV，开始整理你的声音收藏。", "Connect CloudDrive2 WebDAV to explore your collection."),
        ("指定目录中没有受支持的音频文件。", "No supported audio files were found in the selected folder."),
        ("已配置", "Configured"), ("云端音乐库", "Cloud library"), ("你的收藏", "Your favorites"),
        ("首歌曲", "tracks"), ("已同步", "Synced"), ("更新", "updated"),
        ("首曲目已就绪，只读取音频头部与匹配歌词。", "tracks ready; only audio headers and matching lyrics were read."),
        ("设置已保存；路径已校验迁移，旧数据仍保留。 ", "Settings saved. Paths were migrated and the old data was retained. "),
        ("WebDAV 同步失败", "WebDAV sync failed"), ("连接配置无效", "Invalid connection settings"),
        ("无法播放曲目", "Unable to play track"), ("STREAM ERROR", "STREAM ERROR"),
        ("歌词暂不可用", "Lyrics are unavailable"), ("此格式或服务器 Range 响应无法由当前 Windows 解码器播放。", "This format or Range response cannot be played by the current Windows decoder."),
        ("检查完成", "Check complete"), ("CloudDrive Player 更新", "CloudDrive Player update"),
        ("当前已是最新版本，或更新清单未通过安全校验。", "You are up to date, or the update manifest failed validation."),
        ("“是”打开发布页；“否”忽略此版本；“取消”稍后再提醒。", "Yes opens the release page; No ignores this version; Cancel reminds you later."),
        ("设置有误", "Invalid settings"), ("选择文件", "Choose file"),
        ("WEBDAV FOLDER", "WEBDAV FOLDER"), ("选择 WebDAV 曲库目录", "Choose WebDAV library folder"),
        ("双击目录进入；选择当前目录作为扫描根目录。", "Double-click a folder to enter; choose the current folder as the scan root."),
        ("上一级", "Up one level"), ("重新加载", "Reload"), ("目录为空", "The folder is empty"),
        ("选择此目录", "Choose this folder"), ("请先填写服务器地址。", "Enter the server URL first."),
        ("无法浏览 WebDAV 目录", "Unable to browse WebDAV folders"),
        ("缓存、日志、临时、封面、歌词和流缓冲目录不能互相嵌套。",  "Cache, log, temporary, artwork, lyrics and stream directories cannot be nested."),
        ("数据库、清单与凭据文件不能放在可迁移目录内部。", "Database, manifest and credential files cannot be inside a migratable directory."),
        ("按专辑排序", "By album"), ("按文件夹浏览", "Browse by folder"), ("正在同步…", "Syncing…"),
        ("已加入收藏", "Added to favorites"), ("已取消收藏", "Removed from favorites"),
        ("已开启单曲循环", "Repeat is on"), ("已关闭循环", "Repeat is off"), ("已开启随机播放", "Shuffle is on"),
        ("已关闭随机播放", "Shuffle is off"), ("已载入", "Loaded"), ("歌词暂不可用", "Lyrics are unavailable"),
        ("此格式或服务器 Range 响应无法由当前 Windows 解码器播放。", "This format or Range response cannot be played by the current Windows decoder."),
        ("保存或迁移未完成，原设置保持不变。", "Save or migration did not complete; the original settings were kept."),
        ("读取目录 ", "Reading folder "),
        ("已载入", "Loaded"), ("行歌词", "lyric lines"), ("歌词", "LYRICS"),
        ("▶  开始播放", "▶  Start listening"), ("要打开当前歌曲所在的 WebDAV 路径吗？", "Open the WebDAV path for the current track?"),
        ("云端路径：", "Cloud path: "), ("当前已是最新版本，或更新清单未通过安全校验。", "You are up to date, or the update manifest failed validation."),
        ("发现新版本", "New version available"), ("发布日期：", "Published: "),
        ("曲库同步暂不可用，可稍后手动重试。", "Library sync is unavailable. Try again later."),
        ("开始播放", "Start listening"), ("所有曲目", "All tracks"), ("按最近同步排序", "Sorted by most recent sync"),
        ("准备就绪", "Ready"), ("还没有曲目", "No tracks yet"), ("连接 WebDAV 并同步你的音乐目录。", "Connect WebDAV and sync your music folder."),
        ("连接 WebDAV 并同步音乐目录。", "Connect WebDAV and sync the music folder."),
        ("正在载入曲库…", "Loading library…"), ("NOW PLAYING", "NOW PLAYING"), ("选择歌词文件", "Choose lyrics file"),
        ("选择一首曲目", "Choose a track"), ("云端音乐等待播放", "Your cloud music is waiting"), ("LYRICS", "LYRICS"),
        ("歌词会在这里", "Lyrics will appear"), ("轻轻浮现", "here, in time."),
        ("歌词会在这里\n轻轻浮现", "Lyrics will appear\nhere, in time."), ("READY TO STREAM", "READY TO STREAM"),
        ("流式聆听你的云端曲库", "Stream your cloud library"), ("随机播放", "Shuffle"), ("上一首", "Previous track"),
        ("播放 / 暂停", "Play / pause"), ("下一首", "Next track"), ("循环模式", "Repeat mode"),
        ("更多操作", "More actions"), ("收藏 / 取消收藏", "Add or remove favorite"),
        ("正在同步…", "Syncing…"), ("同步失败", "Sync failed"), ("同步暂不可用，可稍后手动重试。", "Sync is unavailable. Try again later."),
        ("曲库同步暂不可用，可稍后手动重试。", "Library sync is unavailable. Try again later."),
        ("连接成功。", "Connection successful."), ("服务器已响应，但根目录为空或无法列举。", "The server responded, but the root is empty or cannot be listed."),
        ("连接测试失败", "Connection test failed"), ("WebDAV 测试", "WebDAV test"), ("WebDAV 连接成功", "WebDAV connected"),
        ("连接已建立，目录为空", "Connected; the folder is empty"), ("连接失败", "Connection failed"),
        ("正在检查更新…", "Checking for updates…"), ("更新检查完成", "Update check complete"), ("更新检查失败", "Update check failed"),
        ("更新地址必须使用 HTTPS。", "The update URL must use HTTPS."), ("更新清单必须使用 HTTPS。", "The update manifest must use HTTPS."),
        ("检查更新", "Check for updates"), ("及时检查新版本", "Check for updates"),
        ("自定义 HTTPS 更新清单 URL（可选；留空使用官方源）", "Custom HTTPS update manifest URL (optional; leave blank for the official source)"),
        ("检查完成", "Check complete"), ("曲目信息", "Track information"), ("未播放", "Nothing is playing"),
        ("设置已保存；路径已校验迁移，旧数据仍保留。", "Settings saved. Paths were migrated and the old data was retained."),
        ("设置未更改", "Settings unchanged"), ("无法播放曲目", "Unable to play track"),
        ("设置 · CloudDrive Player", "Settings · CloudDrive Player"), ("选择目录", "Choose folder"), ("浏览…", "Browse…"), ("语言", "Language"),
        ("中文", "Chinese"), ("英文", "English"), ("取消", "Cancel"), ("测试连接", "Test connection"),
        ("保存设置", "Save settings"), ("设置与连接", "Settings and connection"),
        ("连接标准 WebDAV，管理你的曲库和本地数据。", "Connect to standard WebDAV and manage your library and local storage."),
        ("WEBDAV CONNECTION", "WEBDAV CONNECTION"), ("服务器地址", "Server URL"),
        ("曲库根目录（只遍历此目录及其子目录）", "Library root (only this folder and its children are scanned)"),
        ("用户名", "Username"), ("密码（DPAPI 本机保护）", "Password (protected by Windows DPAPI)"),
        ("排除的根目录子目录，逗号分隔；不会读取其中的内容", "Root subfolders to exclude, comma-separated; excluded contents are not read"),
        ("超时（秒）", "Timeout (seconds)"), ("失败重试", "Retries"), ("扫描并发", "Scan concurrency"),
        ("LOCAL STORAGE", "LOCAL STORAGE"),
        ("迁移目录：先复制到临时目标并校验文件长度，再切换配置；目标必须为空。失败保留旧目录。", "Migration copies to staging, validates files, then switches settings. Destinations must not exist; failures preserve the old data."),
        ("批量自定义存储位置", "Customize storage paths in one step"),
        ("选择根目录后，下列文件和目录会统一迁移到对应位置；保存时检查目标并显示进度。", "Choose a root folder to map all paths below. Destinations are checked and migration progress is shown when you save."),
        ("选择根目录…", "Choose root folder…"), ("选择存储根目录", "Choose storage root folder"),
        ("曲库数据库", "Library database"), ("缓存与素材", "Cache and assets"),
        ("日志 / 临时 / 封面 / 歌词 / 流", "Logs / temp / artwork / lyrics / streams"),
        ("更新清单 / 凭据", "Update manifest / credentials"),
        ("曲库数据库（SQLite，事务更新）", "Library database (SQLite, transactional updates)"),
        ("缓存目录（封面、歌词、流缓冲与更新清单）", "Cache directory (artwork, lyrics, stream buffers and update manifest)"),
        ("日志目录", "Logs directory"), ("临时目录", "Temporary files"), ("封面缓存", "Artwork cache"),
        ("歌词缓存", "Lyrics cache"), ("流缓冲目录", "Stream buffer directory"), ("更新清单缓存文件", "Update manifest cache file"),
        ("DPAPI 凭据文件", "DPAPI credential file"), ("UPDATES & APPEARANCE", "UPDATES & APPEARANCE"),
        ("启动后延迟检查更新（失败静默，不自动下载或安装）", "Check for updates after startup (silent on failure; never auto-downloads or installs)"),
        ("HTTPS 更新清单 URL", "HTTPS update manifest URL"), ("检查频率（小时）", "Check interval (hours)"),
        ("忽略版本", "Ignored version"), ("检查更新", "Check for updates"), ("使用深色主题", "Use dark theme"),
        ("主题", "Theme"), ("跟随系统", "Follow system"), ("浅色", "Light"), ("深色", "Dark"),
        ("播放与输出", "Playback & output"), ("播放", "Play"), ("暂停", "Pause"), ("停止播放", "Stop playback"),
        ("启用可复制的本机流地址（默认关闭）", "Enable shareable local stream addresses (off by default)"),
        ("仅在复制流地址时监听 127.0.0.1。播放器自己的临时流端口不受此设置影响。", "Listens on 127.0.0.1 only when you copy a stream address. The player's private temporary port is unaffected."),
        ("本机流端口（0 表示自动）", "Local stream port (0 for automatic)"),
        ("本机流端口必须介于 0 和 65535 之间。", "The local stream port must be between 0 and 65535."),
        ("复制本机流地址", "Copy local stream address"), ("已复制本机流地址；请勿分享。", "Local stream address copied. Do not share it."),
        ("无法启动本机流输出；请检查端口。", "Could not start the local stream output. Check the port."),
        ("播放失败 · 可重试", "Playback failed · press Play to retry"), ("歌词文件过大。", "The lyrics file is too large."),
        ("无法打开音频；请重试或检查连接、Range 支持与 Windows 解码器。", "Could not open audio. Retry or check the connection, Range support, and Windows codecs."),
        ("已开启列表循环", "Repeat all is on"), ("无法保存收藏。", "Could not save the favorite."),
        ("没有匹配的曲目", "No matching tracks"), ("试试其他搜索关键词。", "Try a different search term."),
        ("此列表暂无曲目", "No tracks in this view"), ("切换到所有音乐以查看曲库。", "Switch to All music to view your library."),
        ("启动后延迟检查更新（失败静默，不自动下载或安装）", "Check for updates after startup (silent on failure; never auto-downloads or installs)")
    ];

    public static string Translate(string text, string language)
    {
        var english = string.Equals(language, "en-US", StringComparison.OrdinalIgnoreCase);
        foreach (var (chinese, translated) in Phrases)
        {
            if (english && text == chinese) return translated;
            if (!english && text == translated) return chinese;
        }
        return text;
    }

    private static string TranslateHeader(string text, string language)
    {
        var english = string.Equals(language, "en-US", StringComparison.OrdinalIgnoreCase);
        return text switch
        {
            "TITLE" or "标题" => english ? "TITLE" : "标题",
            "ALBUM" or "Albums" or "专辑" => english ? "ALBUM" : "专辑",
            "FORMAT" or "格式" => english ? "FORMAT" : "格式",
            "DURATION" or "时长" => english ? "DURATION" : "时长",
            _ => Translate(text, language)
        };
    }

    public static void Apply(DependencyObject root, string language)
    {
        if (root is Window window) window.Title = Translate(window.Title, language);
        if (root is TextBlock textBlock) textBlock.Text = Translate(textBlock.Text, language);
        if (root is Button button)
        {
            if (button.Content is string content) button.Content = Translate(content, language);
            if (button.ToolTip is string tip) button.ToolTip = Translate(tip, language);
        }
        if (root is CheckBox checkBox && checkBox.Content is string checkContent) checkBox.Content = Translate(checkContent, language);
        if (root is ComboBoxItem comboBoxItem && comboBoxItem.Content is string itemContent) comboBoxItem.Content = Translate(itemContent, language);
        if (root is TextBox textBox && textBox.ToolTip is string textTip) textBox.ToolTip = Translate(textTip, language);
        if (root is DataGrid grid)
            foreach (var column in grid.Columns)
                if (column.Header is string header) column.Header = TranslateHeader(header, language);
        foreach (var child in LogicalTreeHelper.GetChildren(root))
            if (child is DependencyObject dependencyObject) Apply(dependencyObject, language);
    }
}
