# EmbyBangumi

面向 Emby Server 4.10.3.0 的剧集、季、单集和图片元数据插件。默认使用 TMDB，配置 TheTVDB 后按 Aired Order 映射。支持百炼双模型术语提取与翻译。

## 安装

1. 停止 Emby，将打包后的 `dist/EmbyBangumi.dll` 放进 Emby 数据目录的 `plugins/`，再启动服务器。只复制此 DLL，构建目录里的 DLL 未合并依赖。验证平台为 Linux x64，需要 .NET 8 宿主及可加载的系统 libsqlite3。
2. 在管理后台左侧打开「高级 → EmbyBangumi」，填写 TMDB API Key。也可从「插件」列表进入同一设置页。若需要代理，填写 Emby 进程可访问的 HTTP 代理地址。容器内 localhost 指向容器自身。
3. 需要按 TheTVDB 分季时填入 TheTVDB v4 API Key，订阅方式的密钥还需 PIN。保存后测试连接，并用 TMDB ID 预览季集映射。
4. 在电视节目媒体库中为剧集、季、单集及图片选择 EmbyBangumi，放到其他远程提供器之前。先用单部剧刷新核对结果。其他提供器可能在本插件返回空结果时补写数据，严格要求一致时停用它们。
5. 配置由 Emby 保存。限制配置目录的读取权限，密钥输入遮罩不代表磁盘加密。缓存和术语保存在服务器数据路径的 EmbyBangumi.db。

## 文件命名

    动画/
      租借女友 (2020)/
        S01/[S01E37][LoliHouse] Kanojo, Okarishimasu - 37 [WebRip 1080p HEVC-10bit AAC SRTx2].mkv
      Re：从零开始的异世界生活 (2016) [tmdbid=65942]/
        S00/[S00E01] 特别篇.mkv
        S02/[S02E01] 正片.mkv

剧集优先用现有 TMDB ID 或文件夹中的 ID，再用根目录标题和年份搜索。文件可直接放在剧集目录，或放在 S01、Season 01、第一季等目录。文件名中的 SxxExx 优先于 Emby 传入的季集号。第一季越界时尝试按 TMDB 正片连续序号查找，保留文件中的本地编号。要在 Emby 显示第二季请使用 S02E01 等分季编号。插件不会重命名或迁移文件。

- 未设置 TVDB_API_KEY 时保留 TMDB 原有季边界，在 finale 后拆分，mid_season 不拆。拆分季和没有原生海报的季会按实际季号查询 TheTVDB 和 fanart.tv，语言优先级由 IMAGE_LANGUAGES 设置。只填 FANART_API_KEY 即可在 finale 模式下查询 fanart.tv 季海报。没有匹配图片时，动画正片季会再查询 Bangumi，最后回退到剧集海报。无对应季简介时留空。
- Bangumi 无需额外密钥。插件向 [Bangumi 搜索接口](https://bangumi.github.io/api/dist.json) 发送 TMDB 剧集原名（keyword）和动画筛选条件（filter.type 为 [2]），只选原名匹配且首播日期与本季第 1 集一致的唯一 TV 动画，使用 images.large 原图。搜索结果按 CACHE_TTL_HOURS 缓存。多条匹配、缺少日期或请求失败时跳过。
- 已配置时以 TheTVDB official 顺序为准，优先匹配可用的单集 ID，结合日期、标题和序号。无法确定的集可能跳过。有效缓存耗尽且 TheTVDB 不可用时暂停季集刮削。更换数据源后清理映射缓存并刷新。
- 特别篇可放在 S00 或「特别篇」目录中，优先使用 TMDB 的 S00 集号命名；常规匹配失败时，插件会去掉标题开头的「第13話」等话数和分段引号、斜线，再尝试唯一匹配以补充 TheTVDB ID。插件默认关闭特别篇自动插队，不再按 TheTVDB 位置或播出日期插入正片季，并返回第 0 季与对应集号以清除旧的插入位置。
- 剧集和季的封面只选竖版海报，同一语言优先选高度较大的原图；剧集同时提供背景图、徽标、缩略图，并在配置 TheTVDB 或 fanart.tv 时补充横幅图、缩略图、徽标和海报。单集剧照保持 TMDB 接口返回顺序且不优先中文或按语言重排；其余图片均按 IMAGE_LANGUAGES（默认 `zh,ja,en`）后接无语言标记图片回退。当按该顺序排在首位的候选图不在 Emby 自动下载允许语言内时，插件会将其语言标记适配为当前首选语言（无首选语言时置空），避免 Emby 跳过日文图改下英文图；其余候选保留原始语言。中文图片按 zh 优先，TMDB 无法可靠区分简繁体。

特别篇（S00）在 TMDB 集号唯一时始终沿用 TMDB 的 S00 编号，不会因 TheTVDB 额外收录剧场版或缺少条目而改号或丢弃；配对成功的 TheTVDB 条目仅用于补充外部 ID 与缺失首播日期。所有特别篇均留在「特别篇」中展示，不自动插入正片季。例如《进击的巨人》（TMDB 1429）与《突击莉莉》（TMDB 94541）的 S00 均按 TMDB 集号保留全部特别篇。即使旧季元数据误写成第 1 季，插件也会按 S00 目录获取特别篇资料和季海报。

将独立剧集的 S01 移到另一部剧的 S00 后，旧的 `season.nfo` 可能仍保留第 1 季的编号。若刷新后仍出现两个第 1 季，先备份该目录的 NFO，将季文件中的 `seasonnumber` 改为 0，并核对季 ID。单集原有的 `displayseason` 和 `displayepisode` 也可能被 Emby 保留。插件会对上述额外集明确返回第 0 季和对应集号，覆盖旧的插入位置。

正片和特别篇先分开比较播出日期。同类中日期缺失、不唯一或不一致时，优先复用旧的 ID 缓存，否则在单集中文详情请求中附带 external_ids，最多并发 4 个。详情缓存与单集刮削共享。

如果 TMDB 正片未匹配，而 TheTVDB 有尚未匹配的特别篇，插件会按播出时间核对候选集。两者日期最多相差 3 天，不能跨过相邻正片的播出日期。双方都提供时长时，差值最多为 5 分钟。只有 TheTVDB Absolute Order 中对应的连续集号唯一指向该特别篇的 ID，且已有 ID 无冲突时，才会建立映射。例如《靠死亡游戏混饭吃。》的 TMDB S01E12 对应 TheTVDB official S00E01，两种文件名均可获取同一集的简介和剧照。若编号冲突，优先使用 official 编号。

## 百炼

在后台设置业务空间的 OpenAI 兼容 Base URL（包含 /compatible-mode/v1，不含 /chat/completions）和 API Key。翻译和提取共用此连接，需确保同一地域有两个模型的调用权限。先保存再测试。默认两个开关均关闭。

- 启用翻译后仅补齐缺失字段，优先日语再英语。默认 qwen-mt-flash，通用聊天模型可改用 openai 协议。失败保留原文。
- 启用术语提取后，首次需要翻译时向 qwen-plus 分批发送番剧名称、简介、角色、季集文本和相关术语，可能产生费用。按剧保存，后续只提取变化内容。避免在资料中包含私人内容。
- 对日语番剧，插件会先用 TMDB 剧集原名搜索 Bangumi。仅当规范化后的完整原名相同、首播日期相差不超过一天且唯一匹配 TV 动画时，才读取角色中日文对照，并把 Bangumi 简介加入模型提取资料。角色缺少中文名或同名对应多个译名时跳过。Bangumi 不可用时仍按原流程提取和翻译。
- 导入 Bangumi 角色名时会规范中点周边空格；当「名・姓」与中文译名按中点一一对应且无歧义时，正文中独立出现的姓/名会自动沿用对应分段译名，并在开启自动应用时纠正旧的自动误译。模型提取阶段会携带本作品已有权威术语及命中的 Bangumi 角色别名，使简称、昵称和别名与完整译名保持一致；片假名词条按词边界匹配，避免误命中普通外来词。
- 日语番剧不再从 TMDB 演职员表单独提取英文角色词条。通过声优原名能唯一配对时，插件将英文角色名作为日语词条的别名。开启自动应用后，首次触发翻译会合并已配对的自动英文角色词条。英文简介复用日语词条的中文译名，手工英文译名仍优先。无法配对的旧词条保留。
- 开启「自动应用无冲突术语」时，Bangumi 角色名会更新该剧已有的自动日语译名。与手工词条冲突时保留手工译名，将建议放入「待确认」。关闭自动应用时，新译名只进入「待确认」。升级后刷新缺少中文简介的单集即可触发导入，命中词条变更后会重新翻译，无需清空全部翻译缓存。
- 打开插件的「番剧」页，选择已有术语的作品，或输入名称搜索 TMDB。输入正整数可直接按 TMDB 剧集 ID 打开。已有作品列表使用本地元数据，缺少标题时显示 ID。
- 在「翻译术语管理」中新增、修改、删除词条，或采用、忽略待确认译名，最后点击「保存术语」。刷新相关单集的元数据以更新译文。
- 同一 TMDB 剧集的各季共享术语。语言和原文相同时，作品词条优先于全局词条，同一范围内手工词条优先。模型提取仅参考本作品，与已有词条冲突时需手动确认。「设置与诊断」中的「全部重新提取」重置所有作品的提取记录并保留词条，下次翻译时执行。
- 连接测试使用已保存配置，模型测试会实际调用服务。

## 构建和测试

使用 .NET 10 或 11 SDK。默认构建使用 NuGet 的 4.10 SDK，正式打包可通过 EmbyDir 指向官方 4.10.3.0 程序集目录。

```sh
dotnet restore
dotnet test tests -c Release
dotnet tool install dotnet-ilrepack --version 2.0.48 --tool-path .tools
ILREPACK="$PWD/.tools/ilrepack" EmbyDir=/opt/emby-server/system ./package.sh
```

开发时参照 .env.example 填写根目录 .env，同名环境变量优先。部署 DLL 无需 .env。以下命令依次运行进程内测试、映射预览、单集详情检查。后两条会使用真实服务，启用 AI 后详情检查可能调用模型。

```sh
dotnet run --project dev
dotnet run --project dev -- 65942
dotnet run --project dev -- 65942 --posters 2
dotnet run --project dev -- 280042 --posters 2
dotnet run --project dev -- 65942 '[S02E01] ReZero.mkv'
```

## 数据来源

[TMDB](https://www.themoviedb.org/) · [TheTVDB](https://thetvdb.com/) · [阿里云百炼](https://help.aliyun.com/zh/model-studio/machine-translation/) · [参考插件](https://github.com/kookxiang/jellyfin-plugin-bangumi)

This product uses the TMDB API but is not endorsed or certified by TMDB.
