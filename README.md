# SW 自动出图工作台 · SolidWorks-AutoDrawing

在 SOLIDWORKS 右侧任务窗格里，**点选零件，查看尺寸，勾选出图**。支持原生可编辑工程图、钣金成形件、装配体总图、分类 BOM 和本机材料库。默认离线，在本机调用 SOLIDWORKS。

A Windows add-in for SOLIDWORKS. Generate linked drawings from saved parts, select components in an assembly, assign materials by configuration, and export a categorized BOM. The interface and drawing defaults are designed for Chinese-language workflows.

[下载源码 ZIP](https://github.com/18557542120/SolidWorks-AutoDrawing/archive/refs/heads/main.zip) · [使用指南](docs/01%20使用指南.md) · [版本记录](CHANGELOG.md) · [MIT](LICENSE)

| 零件出图 | 装配体点选 | 材料库 |
|:---:|:---:|:---:|
| ![零件属性和一键出图](media/home.png) | ![点选三个零件，只出勾选的两件](media/picks.png) | ![按引用配置赋材料](media/materials.png) |

## 第一次使用

准备 64 位 Windows、.NET Framework 4.8 和已授权的本机 SOLIDWORKS。需要 SW 安装目录下的 `api\redist` 接口程序集，并在 SW 中配置可用的工程图模板。**仓库不包含 SOLIDWORKS 软件、厂商 DLL、材料库、商业图框或客户文件。**

1. 下载并解压源码，放到有写权限的本地固定目录。查看构建脚本后，双击 **Build.cmd**。首次构建会自动查找本机 SW 接口，不需要 API 密钥。
2. 打开 SOLIDWORKS，再运行 `build\offline\SwDesk.Start.exe` 试用。启动器、所有 DLL 和 assets 目录要保留在一起。
3. 如需随 SW 自动加载，保存工作并退出 SW。将整个 `build\offline` 目录放到受信任的固定位置，以管理员身份运行其中的 `SwDesk.Setup.exe`，勾选自动加载并点击「注册到 SW 插件列表」。
4. 重开 SW，在「工具 → 插件」勾选「出图工作台」的活动和启动两列。注册后无需重复运行启动器。移除时在原目录的插件管理程序中操作。

不同版本共用插件标识。切换目录或版本前，先用原目录的管理程序移除旧注册。请遵守本机脚本执行策略与组织的软件安装要求。

<details>
<summary>PowerShell 构建、手动选择 SW 版本与测试</summary>

使用 64 位 PowerShell，在解压后的根目录运行。多版本环境建议将路径替换为实际目标 SW 版本的 `api\redist`。

```powershell
$api = 'C:\Program Files\SOLIDWORKS Corp\SOLIDWORKS\api\redist'
.\Build-Local.ps1 -InteropDir $api
.\tests\AllOffline.ps1 -InteropDir $api -Destination 'build\checks'
```

如提示缺少接口，请核对目录中有 `SolidWorks.Interop.sldworks.dll`、`SolidWorks.Interop.swconst.dll`、`SolidWorks.Interop.swpublished.dll`，且三者为相同版本。如 DLL 被占用，请先退出加载该插件的 SW。离线测试不连接正在运行的 SW。独立的 [样件说明](tests/fixtures.md) 涉及实际 COM 操作，应在测试环境执行。

</details>

## 装配体工作流

- **看属性**　在「出图」页点零件、面或边，上方显示最后点选的零件。钣金显示展开长、展开宽和板厚，清单上方另列成形外形。普通零件显示外形尺寸。未确认材料和密度时重量可能为空。
- **改材料**　在 SW 里选一个零件或它的面，进入「材料」。按名称或类别搜索，或点击三个常用项。写入的是引用配置的物理材料。同一文件同配置实例共用材料，修改后需要自行保存。
- **只出所选件**　连续点选加入清单，相同路径和配置去重。取消不需要的勾选，点「出勾选零件图」。工作台在独立后台 SW 会话中按已保存版本出图，图纸默认与模型同目录，重名另存。清空清单不会删除文件。
- **总图与 BOM**　点「出总图」生成装配体图。可在「明细」中选择材料明细表模板、解析轻化组件、批量选件或导出分类 Excel。装配体图侧重焊接组件和机架。

## 标注示例

下面是用合成的三腰孔板实测生成的工程图。三个 10 × 20 腰孔，相邻中心距 30 mm。首末中心距 (60) 作为参考尺寸，关联两端腰孔的几何中心。

![三腰孔板关联工程图示例](media/slot-spacing.png)

默认输出成形图并隐藏切边。折弯圆角和普通直角不逐个标，非直角按成形内夹角处理。优先使用尺寸，孔多且分散时再考虑孔表。具体规则见 [孔槽与缺口](docs/孔槽与缺口.md)、[折弯与尺寸依据](docs/折弯与尺寸依据.md) 和 [整架明细表与序号](docs/整架明细表与序号.md)。

## 适用范围与验证

版本 1.2.3。实际装配体选件、材料写入、后台出图及三腰孔样件在 SW 2022 SP5 环境验证。SW 2020 做过接口编译和静态对比，尚未在 SW 2020 实机完成相同验收。其他版本需在目标环境测试。

建议先试原生、单实体、已保存的钣金件。轻化组件需先解析。批量出图会过滤标准件、虚拟件和不符合条件的引用。多实体焊件、复杂折边、遮挡及非标准孔可能需要人工补充。后台出图需要能够额外启动一个本机 SW 进程。出图后应检查视图、标注关联、材料、公差和工艺要求，完成审签后再用于生产。

## 可选联网功能

默认构建关闭联网功能。需要联网版时，运行 `.\Build-Local.ps1 -EnableOnline`，使用 `build\online` 中的程序。选择 API 或 Codex 前，阅读 [数据处理说明](docs/02%20公司规则与合格图.md) 和 [安全说明](SECURITY.md)。联网功能按所选模式发送规则文字或审图摘要。授权、费用和数据合规由使用者确认。请勿把密钥或保密内容写入项目。

## 参与项目

欢迎提交 [Issue](https://github.com/18557542120/SolidWorks-AutoDrawing/issues) 和可重复验证的改进。请使用脱敏的合成样件。参阅 [贡献指南](CONTRIBUTING.md)。

本项目为独立开发的第三方插件，与 SOLIDWORKS 官方无隶属或背书关系。原始代码和自有文档按 [MIT 许可](LICENSE) 提供。第三方商标、标准、软件、接口程序集和链接资料归原权利人所有。
