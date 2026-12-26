# 知答 QuizKit

> 基于 .NET 8 / WPF 的桌面题库与答题系统：Word 题库自动解析、交互作答、自动判分、成绩报告，支持 AI 语义判题与多平台消息推送。

![.NET 8](https://img.shields.io/badge/.NET-8.0-512BD4)
![WPF](https://img.shields.io/badge/UI-WPF-0078D4)
![Platform](https://img.shields.io/badge/Windows-x64-0078D4)
![Version](https://img.shields.io/badge/version-1.8.0-44cc11)

## 简介

**知答 QuizKit** 是一款面向个人备考、自测与教学测验的 Windows 桌面应用。把整理好的 Word（`.docx`）题库导入后，即可在应用内按题库作答；系统自动判分并生成逐题反馈、题型统计与等级评语。核心逻辑与界面分离，核心库可独立复用，配套提供示例题库、测试工程与题库样例生成工具。

## 功能特性

- **多题型支持**：单选、多选、判断、填空、简答五种题型，支持多空填空、简答关键词与参考答案解析。
- **Word 题库解析**：从 `.docx` 自动识别题型分组、题干、A/B/C/D 选项、标准答案、解析、评分关键词与分值；兼容整段答案区、内联答案标记、表格排版等常见试卷格式。
- **交互答题**：按题库分组顺序作答，记录答题用时，支持回看历史作答记录。
- **自动判分**：
  - 本地规则引擎完全离线、确定性判分；客观题精确匹配，填空按多可接受表述匹配，简答按关键词命中计分。
  - 可选接入 OpenAI 兼容 Chat Completions 接口，对主观题做语义判分与点评；超时、置信度不足时自动回退本地规则。
- **成绩报告**：汇总总分、得分率、正确率、答对 / 部分得分 / 错误 / 未答统计、分题型得分，按得分率给出优秀 / 良好 / 合格 / 待提升等级评语。
- **伪随机变式**：可选开启题目变式生成，按全局种子或单题种子派生，支持选项乱序、占位参数替换；同一套种子下答题与判分保持一致。
- **选题与分批**：题库内随机抽题、按题量分批组卷。
- **消息通知与平台对接**：内置 Telegram、QQ、微信公众号三类平台适配，支持判题结果、系统状态、自定义消息三类推送场景，可通过 Webhook 与第三方系统联动。
- **本地存储**：题库、作答历史、进行中的会话、判题与平台配置均持久化到本地。

## 技术栈

| 层 | 说明 |
| --- | --- |
| 框架 | .NET 8（`net8.0` / `net8.0-windows`） |
| 界面 | WPF（XAML + ViewModel） |
| 语言 | C#（Nullable 启用，最新语言版本） |
| 打包 | WiX（`installer/Product.wxs`，生成 MSI 安装包） |

## 目录结构

```
QuizKit/
├── TikuMaster.slnx              # 解决方案
├── src/
│   ├── TikuMaster.App/          # WPF 桌面应用（界面、视图模型、主题、资源）
│   └── TikuMaster.Core/         # 核心库：模型、导入解析、判分、随机变式、选题、通知、平台集成
├── tests/
│   └── TikuMaster.Tests/        # 集成测试 / 自测工程
├── tools/
│   └── SampleGenerator/         # 题库样例生成工具
├── installer/
│   └── Product.wxs              # WiX 安装包定义
├── samples/                     # 示例题库（.docx）
└── scripts/                     # 辅助脚本
```

## 快速开始

### 环境要求

- Windows 10 / 11（x64）
- [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0)

### 构建与运行

```powershell
# 还原依赖并构建
dotnet restore
dotnet build

# 运行 WPF 应用
dotnet run --project src/TikuMaster.App
```

### 运行测试工程

```powershell
dotnet run --project tests/TikuMaster.Tests
```

### 打包安装包

使用 WiX 工具集按 `installer/Product.wxs` 生成 Windows MSI 安装包（脚本见 `scripts/`）。

## 题库格式示例

`samples/` 目录提供多种排版的示例题库，涵盖单选 / 多选 / 判断 / 填空 / 简答、表格格式与伪随机变式。将 `.docx` 通过应用内导入页面选择即可解析入库。

## 配置说明

- **AI 判题**：在设置中选择规则引擎或 OpenAI 兼容接口，填写接口地址、API Key、模型名；可分别控制是否对客观题 / 主观题启用 AI 判分，并设置超时、重试与最低置信度阈值。
- **平台推送**：在设置中启用 Telegram / QQ / 微信公众号或自定义 Webhook，按平台字段填写参数；判题结果、系统状态与自定义消息可分别配置推送开关。

## 版本

当前版本 **1.8.0**（见各 `.csproj`）。

## 许可

Copyright © 2026 Kou Shigehiro. 保留所有权利。
