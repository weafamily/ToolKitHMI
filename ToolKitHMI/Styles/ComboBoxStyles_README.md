# MaterialComboBoxStyles 使用说明

## 概述

`MaterialComboBoxStyles.xaml` 是一套受 Material Design 启发的 WPF ComboBox 控件样式，
采用**填充式（filled variant）**设计，以底部强调线（accent line）替代传统全边框。

---

## 一、样式资源键

| 资源键 | 目标类型 | 用途 |
|--------|----------|------|
| `MaterialComboBoxStyle` | ComboBox | ComboBox 主样式 |
| 内置（自动） | ComboBoxItem | 下拉项样式 |

---

## 二、颜色系统

样式内置完整的 Material 色彩体系，所有颜色通过 `SolidColorBrush` 资源定义，可全局覆盖：

| 资源键 | 用途 | 默认值 |
|--------|------|--------|
| `MaterialComboBoxSurfaceBrush` | 填充底色 | #F5F5F5 |
| `MaterialComboBoxHoverBrush` | 悬停底色 | #EEEEEE |
| `MaterialComboBoxFocusedBrush` | 下拉打开底色 | #E8F0FE |
| `MaterialComboBoxAccentBrush` | 强调色（激活底边线） | #1976D2 |
| `MaterialComboBoxInactiveBrush` | 底边线默认色 | #BDBDBD |
| `MaterialComboBoxTextBrush` | 主要文字色 | #212121 |
| `MaterialComboBoxSecondaryBrush` | 次要文字/箭头色 | #757575 |
| `MaterialComboBoxItemHoverBrush` | 下拉项悬停色 | #E3F2FD |
| `MaterialComboBoxItemSelectedBrush` | 下拉项选中色 | #BBDEFB |

### 自定义颜色

在 `App.xaml` 中覆盖对应资源：

```xml
<SolidColorBrush x:Key="MaterialComboBoxAccentBrush" Color="#FF5722" />
<SolidColorBrush x:Key="MaterialComboBoxSurfaceBrush" Color="#FAFAFA" />
```

---

## 三、使用方式

### 3.1 引入样式文件

在 `App.xaml` 的 `ResourceDictionary.MergedDictionaries` 中添加：

```xml
<ResourceDictionary Source="Styles/MaterialComboBoxStyles.xaml" />
```

### 3.2 基本用法

```xml
<ComboBox Style="{StaticResource MaterialComboBoxStyle}"
          ItemsSource="{Binding DriverTypes}"
          SelectedItem="{Binding SelectedDriverType}" />
```

### 3.3 带占位提示

```xml
<ComboBox Style="{StaticResource MaterialComboBoxStyle}"
          ItemsSource="{Binding Options}"
          SelectedItem="{Binding SelectedOption}"
          IsEditable="True"
          Text="请选择..." />
```

---

## 四、交互行为

| 状态 | 触发器 | 视觉效果 |
|------|--------|----------|
| 默认 | 无 | 浅灰填充 `#F5F5F5` + 1px 灰色底边线 |
| 悬停 | `IsMouseOver=True` | 底色加深 `#EEEEEE` + 底边线变蓝 |
| 下拉打开 | `IsChecked=True` | 底色淡蓝 `#E8F0FE` + 底边线 2px 蓝色 |
| 项悬停 | `IsMouseOver=True` | 浅蓝底色 `#E3F2FD` |
| 项选中 | `IsSelected=True` | 中蓝底色 `#BBDEFB` |
| 项选中+悬停 | MultiTrigger | 深蓝底色 `#90CAF9` |
| 下拉菜单 | 弹出 | 白色背景 + 浮起阴影效果 |

---

## 五、设计特点

- **填充式设计（filled variant）**：ComboBox 整体有浅灰底色，区别于传统的全边框样式
- **底部强调线（accent line）**：以底部线条变化代替全边框，悬停/下拉时线条变为蓝色并加粗
- **圆角顶部**：主体 `4,4,0,0` 圆角，下拉菜单 `0,0,4,4` 圆角，构成一体感
- **浮起阴影**：下拉菜单使用 `DropShadowEffect` 产生托浮感
- **虚拟化支持**：内置 VirtualizingStackPanel，大批量数据流畅滚动

---

## 六、迁移指南（从 ToolbarComboBoxStyle）

```xml
<!-- 旧样式 -->
<ComboBox Style="{StaticResource ToolbarComboBoxStyle}" />

<!-- 新样式 -->
<ComboBox Style="{StaticResource MaterialComboBoxStyle}" />
```

视觉差异：
- 旧：全边框 + BorderBrush 变色
- 新：填充底色 + 底部强调线变色加粗
