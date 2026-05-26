# HMI Studio

面向智能座舱 HMI 团队的端到端可视化协作工具链：从 Figma 导入、车模与命名标准化、场景搭建与预览、到工程包导出，一条流水线打通设计与工程。

> Package: `com.hmi.workspace` · Tuanjie / Unity 2022.3+

## 功能模块

| 模块 | 说明 |
|------|------|
| 工作台首页（Home） | 资产规模、依赖状态与下一步操作的总览入口 |
| 资产浏览（AssetGrid） | 按材质 / 模型 / 特效分类，支持搜索、网格 / 列表切换、缩放 |
| 批量替换（BatchReplace） | 选中目标后预览候选材质，一键批量替换并支持撤销 |
| 材质对比（Compare） | A/B 双栏对比材质属性差异 |
| 场景搭建（SceneBuilder） | 基于模板配置照明、相机、天气、地面、天空，一键生成场景 |
| 场景预览（ScenePreview） | 内嵌预览相机，实时查看场景效果 |
| 车辆配置（VehicleSetup） | 导入 FBX、解析零件结构、绑定材质并导出 Schema |
| 逻辑流编辑（LogicFlow） | 节点式交互流程编排（点击 / 高亮 / 切换材质 / 播放动画等） |
| Figma 导入（FigmaBridge） | 拉取 Figma 节点、生成 HMI Layout IR、构建 UGUI / UXML 布局 |
| 导入 / 导出（Import / Export） | 工程资源导入与对外发布包导出 |
| 上下文面板（InspectorPanel / AIContext） | 跟随当前工作区切换的状态说明与下一步引导 |

## 环境要求

- **Tuanjie Engine** (Unity China) 2022.3 或更高
- **HMIRP Core** `com.unity.render-pipelines.universal` ≥ 1.0.3

完整功能建议安装以下四个 HMIRP 包，工具会自动识别 git URL / 本地路径 / Package Manager 安装的版本：

| 包名 | 最低版本 | 影响范围 |
|------|---------|---------|
| `com.unity.render-pipelines.universal` | 1.0.3 | 材质预览、场景搭建、批量替换 |
| `com.tuanjie.hmirp.shaderlibrary` | 1.0.3 | Shader 浏览与替换 |
| `com.tuanjie.hmirp.materiallibrary` | 1.0.4 | 材质库内容 |
| `com.tuanjie.render-pipelines.hmirp.staterendersystem` | 1.0.4 | 高级状态效果 |

依赖未完整安装时工具会进入降级模式，仍可使用资产浏览、车辆配置等不依赖渲染管线的功能。

## 安装

将 `com.hmi.workspace` 添加到项目的 `Packages/manifest.json`：

```json
"com.hmi.workspace": "file:../path/to/HMI Studio"
```

或通过 git URL（替换为实际仓库地址）：

```json
"com.hmi.workspace": "https://<your-host>/<your-repo>.git"
```

## 打开

Unity 菜单栏：**Window → HMI Studio** 进入主工作区（Launch Pad）。

## 目录结构

```
Editor/
  Bootstrap/          # 编辑器启动与窗口注册
  Controllers/        # 各模块控制器（资产、场景、车辆、逻辑、导出等）
  Core/               # Observable / EventChannel / PerfTrace 等基础设施
  Data/               # 状态与数据模型
  Services/           # 资产、依赖、预览、撤销、包管理等服务
  Views/              # 工作区各面板视图（Home / AssetGrid / SceneBuilder 等）
  FigmaBridge/        # Figma 节点抓取与 HMI Layout IR / UGUI / UXML 构建
  LogicFlowEditor/    # 节点式逻辑编辑器
  Resources/          # 内置图标、设置等
  Images/             # 欢迎页 hero / 卡片图
  USS/  UXML/         # 界面样式与布局
  Tests/              # 编辑器单元测试
Runtime/
  Logic/              # 运行时逻辑节点（触发器 / 动作 / 组件）
package.json
```

## 程序集

| Assembly | 平台 | 说明 |
|----------|------|------|
| `HmiStudio.Ui` | Editor | 主工作区 UI、Controllers、Services、Views |
| `HmiStudio.FigmaBridge` | Editor | Figma 导入与布局构建 |
| `HmiStudio.LogicFlow.Runtime` | Runtime | 运行时逻辑节点与执行器 |
| `HmiStudio.Tests` | Editor | 单元测试 |

## 版本

当前版本：**0.1.0**

