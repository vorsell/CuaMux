# 面板语言包 / Panel languages

[English](#english) · [使用指南 / Guides](Index.md)

## 添加翻译

1. 以 [En.json](../Source/CuaMux.Panel/Languages/En.json) 为字段清单，在 [Languages](../Source/CuaMux.Panel/Languages/) 下新建 `fr-CA.json`。也可以新建 `fr-CA/`，把文案分到 `Common.json`、`Settings.json` 等文件。一个语言代码只用一种布局。只扫描一层子目录。
2. 每份文件使用 UTF-8 JSON 对象。整个语言包只写一次 `"languageName": "Français (Canada)"`，这是下拉框显示的名字。保留字段名的大小写、非空字符串和 `{0}`、`{1}` 等占位符。占位符可以换序。
3. 在项目根目录用 PowerShell 7 运行 [检查脚本](../Scripts/Test-Languages.ps1)。脚本使用 .NET 语言包解析器，无需构建或启动面板。

```powershell
./Scripts/Test-Languages.ps1
./Scripts/Test-Languages.ps1 -Path ./Results/bin/CuaMux.Panel/release/Languages
```

4. 构建时会把语言包复制到面板程序旁的 `Languages`。测试现成版本时也可以直接将语言包放到该目录，重启面板后在外观设置里选择。发布时保留该目录。

`gui.language` 使用文件名或文件夹名中的语言代码，例如 `zh`、`en`、`fr-ca`。代码不区分大小写。缺少有效的 `languageName` 时显示代码。面板按**当前语言 → 英语 → 字段名**逐项查找。遇到空值或与英语不一致的占位符时，面板跳过该项，仍可使用其余翻译。

检查脚本以英语为基准，报告无效文件、重复语言代码、重复字段、缺项、多余字段、空值和占位符差异。发现问题时返回失败。翻译是否准确需要人工判断。

## English

1. Use [En.json](../Source/CuaMux.Panel/Languages/En.json) as the key list. Add either `fr-CA.json` or a folder such as `fr-CA/` with files such as `Common.json` and `Settings.json` under [Languages](../Source/CuaMux.Panel/Languages/). Use one layout per language. The panel scans only the first level of subfolders.
2. Use UTF-8 JSON objects. Set `"languageName": "Français (Canada)"` once across the pack for the menu label. Preserve key casing and provide nonempty strings. Keep all placeholders such as `{0}` and `{1}`. You can reorder them.
3. Run `./Scripts/Test-Languages.ps1` from the repository root in PowerShell 7. The script uses the .NET language pack parser and requires no build. Use `-Path` to check another directory containing all packs.
4. A build copies the files into `Languages` beside the panel executable. To try a translation directly, place it there, restart the panel and choose the language under Appearance. Include that directory when distributing the panel.

The filename or folder name supplies the case-insensitive `gui.language` code, such as `zh`, `en` or `fr-ca`. The menu shows this code when `languageName` is missing. For each string the panel tries **the selected language → English → the key itself**. Empty values and mismatched placeholders fall back individually.

The checker uses English as the reference and fails on invalid files, duplicate codes or keys, missing or extra keys, empty values and placeholder mismatches. Translation accuracy requires human review.
