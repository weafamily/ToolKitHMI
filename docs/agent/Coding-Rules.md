# 编码规则

## 一、代码风格与命名

### 1.1 命名（P2）

- 类型、属性、方法、枚举使用 PascalCase；接口以 `I` 开头；私有字段 `_camelCase`；私有静态字段 `s_camelCase`。
- 异步方法使用 `Async` 前缀（项目约定，如 `AsyncSend`、`AsyncConnect`）；若未来对外发布类库/插件，使用 `XxxAsync` 后缀；重写 BCL 或实现框架接口时跟随原有成员名（如 `ReadAsync`、`DisposeAsync`）。
- 事件使用 `EventHandler` / `EventHandler<TEventArgs>`；MVVM 命令属性以 `Command` 结尾。
- 缩进、换行、编码由 `.editorconfig` 约束，评审不逐条检查格式。

### 1.2 文件编码（P1）

- 新增/修改文本文件统一 UTF-8（无 BOM）。
- 文件 IO 显式指定 `Encoding.UTF8` 或 `new UTF8Encoding(false)`，禁止依赖 `Encoding.Default`。
- 例外：与硬件协议交互的字节流解码可使用 `Encoding.ASCII`，需在调用处注释说明。

### 1.3 文件组织（P2）

- 默认一个顶层类型一个文件，文件名与主类型名一致。
- 紧耦合配套类型、私有/`file` 类型、`partial` 类与生成代码可随主类型同文件。
- 命名空间与物理目录一致：`Allinone.{相对路径，以 . 分隔}`。

### 1.4 注释（P2）

- 新增 `public`/`protected` 类型与成员必须有 XML 文档注释；接口成员注释强制。
- 修改行为、签名或参数语义时，同一提交内同步更新注释；注释只描述当前实际行为。
- 删除过期注释与被注释掉的死代码。

### 1.5 不可信输入与文件边界（P0）

- 外部文件（Excel / JSON / DBC / 头文件）与剪贴板文本一律视为不可信输入：限制文件大小、行数、集合深度与扩展名（项目默认上限：Excel 50MB/10 万行、JSON 5MB/深度 32、剪贴板 64KB）；解析失败给可读错误，不执行文件中的宏、脚本或命令。
- 支持 DTD / 外部实体的解析器（XML、Office Open XML 等）必须显式关闭（如 `DtdProcessing.Prohibit`、`XmlResolver = null`）；JSON 禁止多态类型反序列化，目标必须是固定 DTO。
- 导出 CSV / Excel 时，对以 `=`、`+`、`-`、`@` 开头的文本做公式转义（CSV 前置 `'` 并加引号；XLSX 写入文本单元格）。
- 文件写入路径必须 `Path.GetFullPath` 规范化并验证仍在受控根目录内；禁止直接拼接未验证的外部输入；覆盖前确认，优先“临时文件 + 原子替换”。
- 原生 DLL 仅从嵌入资源解压到 `%LOCALAPPDATA%\Allinone\native\{version}`（ACL 限制、随机子目录、哈希校验）或绝对路径加载；禁止按名称从当前工作目录、用户可写目录或 `PATH` 搜索；加载前校验文件存在与目标架构。
