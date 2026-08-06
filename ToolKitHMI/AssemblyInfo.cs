using System.Runtime.CompilerServices;
using System.Windows;

[assembly: ThemeInfo(
    ResourceDictionaryLocation.None,            //where theme specific resource dictionaries are located
                                                //(used if a resource is not found in the page,
                                                // or application resource dictionaries)
    ResourceDictionaryLocation.SourceAssembly   //where the generic resource dictionary is located
                                                //(used if a resource is not found in the page,
                                                // app, or any theme resource dictionaries)
)]

// 暴露内部类型给测试工程，便于对导出行模型/合并逻辑做单元测试
[assembly: InternalsVisibleTo("ToolKitHMI.Tests")]
