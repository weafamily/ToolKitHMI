# DataGridStyles 使用说明

## 概述

`DataGridStyles.xaml` 是一套受 Material Design 启发的 WPF DataGrid 控件样式，
提供了完整的颜色系统、多种主题变体和丰富的交互反馈。
所有样式均为独立实现，**不依赖** MaterialDesignInXamlToolkit 等外部库。

---

## 一、颜色系统

样式内置一套完整的 Material Design 色彩体系，所有颜色集中在文件顶部，
通过 `SolidColorBrush` 资源定义，便于全局定制：

| 资源键 | 用途 | 默认值 |
|--------|------|--------|
| `MaterialPrimaryBrush` | 主色（选中、激活） | #1976D2 |
| `MaterialPrimaryLightBrush` | 主色浅色（背景/边框） | #BBDEFB |
| `MaterialPrimaryDarkBrush` | 主色深色（文字强调） | #1565C0 |
| `MaterialAccentBrush` | 强调色 | #FF4081 |
| `MaterialSurfaceBrush` | 表面色（DataGrid 背景） | #FFFFFF |
| `MaterialBackgroundBrush` | 页面背景色 | #FAFAFA |
| `MaterialTextPrimaryBrush` | 主要文字色 | #212121 |
| `MaterialTextSecondaryBrush` | 次要文字色 | #757575 |
| `MaterialDividerBrush` | 分割线色 | #E0E0E0 |
| `MaterialGridLineBrush` | 网格线色 | #EEEEEE |
| `MaterialRowHoverBrush` | 行悬停背景色 | #F5F5F5 |
| `MaterialRowSelectedBrush` | 行选中背景色 | #E3F2FD |
| `MaterialRowAlternateBrush` | 交替行背景色 | #F8F9FB |
| `MaterialErrorBrush` | 错误色 | #D32F2F |
| `MaterialWarningBrush` | 警告色 | #F57C00 |
| `MaterialSuccessBrush` | 成功色 | #388E3C |

### 自定义颜色

在 `App.xaml` 中覆盖对应资源即可全局换肤：

```xml
<Application.Resources>
    <ResourceDictionary>
        <ResourceDictionary.MergedDictionaries>
            <ResourceDictionary Source="Styles/DataGridStyles.xaml" />
        </ResourceDictionary.MergedDictionaries>

        <!-- 覆盖主色为橙色 -->
        <SolidColorBrush x:Key="MaterialPrimaryBrush" Color="#FF5722" />
        <SolidColorBrush x:Key="MaterialRowSelectedBrush" Color="#FBE9E7" />
        <SolidColorBrush x:Key="MaterialSortArrowBrush" Color="#FF5722" />
    </ResourceDictionary>
</Application.Resources>
```

---

## 二、样式资源键对照表

| 资源键 | 目标类型 | 用途 |
|--------|----------|------|
| `MaterialDataGridStyle` | DataGrid | 主样式（完整版，含虚拟化配置） |
| `MaterialDataGridStyle.Dense` | DataGrid | 密集模式（大数据量场景） |
| `MaterialDataGridStyle.Flat` | DataGrid | 无阴影平面版（卡片内部） |
| `MaterialDataGridRowStyle` | DataGridRow | 行样式 |
| `MaterialDataGridCellStyle` | DataGridCell | 单元格样式 |
| `MaterialDataGridColumnHeaderStyle` | DataGridColumnHeader | 列头样式 |
| `MaterialDataGridTextColumnStyle` | DataGridTextColumn | 文本列样式 |

### 行高策略

| 样式 | 行高 | 说明 |
|------|------|------|
| `MaterialDataGridStyle` | **自适应（NaN）** | 单行取 `MinRowHeight=28` 地板；`TextWrapping="Wrap"` 的单元格换行后行高自动扩展，内容不被裁剪 |
| `MaterialDataGridStyle.Dense` | 固定 26px | 大数据量紧凑场景，保持固定行高 |
| `MaterialDataGridStyle.Flat` | 自适应（继承主样式） | 同主样式 |

需要单行省略号（不换行）的列请自行设置 `TextTrimming="CharacterEllipsis"`（参考 UdsToolView）；
需要固定行高的页面可局部覆盖 `RowHeight`（参考 UdsToolView `RowHeight="26"`）。

---

## 三、使用方式

### 3.1 基本用法（推荐）

直接将 `Style` 属性设置为 `MaterialDataGridStyle`：

```xml
<DataGrid ItemsSource="{{Binding YourCollection}}"
          Style="{{StaticResource MaterialDataGridStyle}}">
    <DataGrid.Columns>
        <DataGridTextColumn Header="名称" Binding="{{Binding Name}}" Width="*" />
        <DataGridTextColumn Header="数值" Binding="{{Binding Value}}" Width="100" />
    </DataGrid.Columns>
</DataGrid>
```

子样式（`RowStyle`/`CellStyle`/`ColumnHeaderStyle`）自动级联，无需显式设置。

### 3.2 显式指定子样式

需要单独覆盖某个子样式时：

```xml
<DataGrid ItemsSource="{{Binding Messages}}"
          Style="{{StaticResource MaterialDataGridStyle}}"
          RowStyle="{{StaticResource MaterialDataGridRowStyle}}"
          CellStyle="{{StaticResource MaterialDataGridCellStyle}}"
          ColumnHeaderStyle="{{StaticResource MaterialDataGridColumnHeaderStyle}}">
```

### 3.3 外部扩展行样式（数据驱动条件格式）

根据数据值动态改变行背景：

```xml
<DataGrid ItemsSource="{{Binding Alerts}}"
          Style="{{StaticResource MaterialDataGridStyle}}">
    <DataGrid.RowStyle>
        <Style TargetType="DataGridRow" BasedOn="{{StaticResource MaterialDataGridRowStyle}}">
            <Style.Triggers>
                <DataTrigger Binding="{{Binding IsCritical}}" Value="True">
                    <Setter Property="Background" Value="#FFF3E0" />
                    <Setter Property="Foreground" Value="#E65100" />
                </DataTrigger>
            </Style.Triggers>
        </Style>
    </DataGrid.RowStyle>
</DataGrid>
```

### 3.4 密集模式（大量数据场景）

```xml
<DataGrid ItemsSource="{{Binding LargeCollection}}"
          Style="{{StaticResource MaterialDataGridStyle.Dense}}"
          VirtualizingPanel.IsVirtualizing="True"
          VirtualizingPanel.VirtualizationMode="Recycling">
    ...
</DataGrid>
```

密集模式特点：行高 26px、列头 30px、字号 11.5、紧凑内边距。

### 3.5 无阴影平面版（嵌入卡片或面板内部）

```xml
<Border CornerRadius="6" Background="#FEFEFF" Margin="8">
    <DataGrid ItemsSource="{{Binding Data}}"
              Style="{{StaticResource MaterialDataGridStyle.Flat}}">
        ...
    </DataGrid>
</Border>
```

### 3.6 可编辑模式

```xml
<DataGrid ItemsSource="{{Binding EditableCollection}}"
          Style="{{StaticResource MaterialDataGridStyle}}"
          IsReadOnly="False">
    <DataGrid.Columns>
        <DataGridTextColumn Header="名称" Binding="{{Binding Name}}" />
        <DataGridTextColumn Header="数值" Binding="{{Binding Value}}" />
    </DataGrid.Columns>
</DataGrid>
```

编辑态下单元格底部会显示蓝色下划线指示器。

---

## 四、交互行为详解

| 交互行为 | 触发器 | 视觉效果 |
|----------|--------|----------|
| 行悬停 | `IsMouseOver=True` | 浅灰底色 (#F5F5F5) |
| 行选中（焦点内） | `IsSelected=True` | 无整行底色 + 底部 2px 主色高亮边框 (#1976D2) |
| 行选中（失焦） | MultiTrigger | 取消高亮，回退默认（无底边框、无底色） |
| 交替行 | `AlternationCount=2` | 极浅灰底色 (#F8F9FB) |
| 列头悬停 | `IsMouseOver=True` | 浅灰底色 (#F0F0F0) |
| 列头按下 | `IsPressed=True` | 灰底色 (#E0E0E0) |
| 升序排序 | `SortDirection=Ascending` | 列头蓝色底边线 + 朝上三角箭头 |
| 降序排序 | `SortDirection=Descending` | 列头蓝色底边线 + 朝下三角箭头 |
| 单元格编辑 | `IsEditing=True` | 单元格背景淡蓝 + 蓝色底边线 |

---

## 五、键盘导航

DataGrid 支持完整的键盘导航操作：

| 快捷键 | 功能 |
|--------|------|
| ↑ ↓ | 上下行导航 |
| ← → | 左右列导航 |
| Home/End | 跳转到首/末行 |
| PageUp/PageDown | 上/下翻页 |
| Ctrl+A | 多选模式下行全选 |
| Tab | 编辑模式下列间跳转 |
| F2 | 进入编辑模式 |
| Esc | 退出编辑模式 |

---

## 六、性能配置

样式内置了以下虚拟化配置，适合大量数据的流畅滚动：

| 配置项 | 值 | 说明 |
|--------|-----|------|
| EnableRowVirtualization | True | 行虚拟化 |
| EnableColumnVirtualization | True | 列虚拟化 |
| VirtualizationMode | Recycling | 容器复用（减少GC） |
| ScrollUnit | Pixel | 像素级平滑滚动 |
| CacheLength | 1,1 | 前后各缓存一页 |
| IsDeferredScrollingEnabled | True | 延迟滚动渲染 |

---

## 七、迁移指南（从旧版样式）

原有样式键（v1）与新样式键（v2）对照：

| 旧键（v1） | 新键（v2） |
|------------|------------|
| `DataGridBaseStyle` | `MaterialDataGridStyle` |
| `DataGridRowStyle` | `MaterialDataGridRowStyle` |
| `DataGridCellStyle` | `MaterialDataGridCellStyle` |
| `DataGridColumnHeaderStyle` | `MaterialDataGridColumnHeaderStyle` |
| `DataGridTextColumnStyle` | `MaterialDataGridTextColumnStyle` |

只需全局搜索替换即可完成迁移。

---

## 八、典型示例

```xml
<!-- 带外部边框和圆角的完整 DataGrid -->
<Border Background="#FEFEFF"
        CornerRadius="8"
        BorderBrush="#DDE0E8"
        BorderThickness="1">
    <Border.Effect>
        <DropShadowEffect Color="#000" Direction="270"
                          ShadowDepth="2" BlurRadius="6" Opacity="0.06" />
    </Border.Effect>
    <DataGrid ItemsSource="{{Binding Messages}}"
              Style="{{StaticResource MaterialDataGridStyle}}">
        <DataGrid.Columns>
            <DataGridTextColumn Header="时间" Binding="{{Binding Timestamp}}" Width="120" />
            <DataGridTextColumn Header="ID" Binding="{{Binding Identifier}}" Width="80" />
            <DataGridTextColumn Header="数据" Binding="{{Binding RawData}}" Width="*" />
            <DataGridTextColumn Header="通道" Binding="{{Binding Channel}}" Width="60" />
        </DataGrid.Columns>
    </DataGrid>
</Border>
```
