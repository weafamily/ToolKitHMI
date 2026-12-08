using System;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using Allinone.Services.Can.Hardware;
using FluentAssertions;
using Xunit;

namespace Allinone.Tests.Services
{
    /// <summary>
    /// 原生驱动互操作契约（无需硬件、无需加载原生库）。
    /// <para>
    /// 覆盖 R-06/R-07 的高风险面：自建 P/Invoke 的 DLL/入口点/调用约定/参数宽度、
    /// 以及回调委托的 ABI。任何一项被改动都会被默认 CI 立即捕获，
    /// 不再依赖“装了驱动的机器上跑一遍”才发现。
    /// </para>
    /// </summary>
    public class CanDriverInteropContractTests
    {
        private const BindingFlags NativeFlags = BindingFlags.NonPublic | BindingFlags.Static;

        private static MethodInfo NativeMethod(Type owner, string name)
        {
            var method = owner.GetMethod(name, NativeFlags);
            method.Should().NotBeNull(
                $"{owner.Name}.{name} 是原生互操作入口；改名/删除必须同步更新本契约测试");
            return method!;
        }

        private static DllImportAttribute Import(MethodInfo method)
        {
            var attribute = method.GetCustomAttribute<DllImportAttribute>();
            attribute.Should().NotBeNull($"{method.Name} 必须保留 DllImport 声明");
            return attribute!;
        }

        [Fact]
        public void Kvaser_NotifyCallback_KeepsStdCallAbiAndDelegateShape()
        {
            var method = NativeMethod(typeof(KvaserCanService), "SetNotifyCallbackNative");
            var import = Import(method);

            import.Value.Should().Be("canlib32.dll");
            import.EntryPoint.Should().Be("kvSetNotifyCallback");
            import.CallingConvention.Should().Be(CallingConvention.StdCall,
                "kvSetNotifyCallback 在 32 位 Windows 上是 stdcall，改错会导致回调栈失衡");

            method.ReturnType.Should().Be(typeof(int));

            var parameters = method.GetParameters();
            parameters.Should().HaveCount(4);
            parameters[0].ParameterType.Should().Be(typeof(int));
            typeof(Delegate).IsAssignableFrom(parameters[1].ParameterType).Should().BeTrue(
                "第二个参数必须仍是回调委托");
            parameters[2].ParameterType.Should().Be(typeof(IntPtr));
            parameters[3].ParameterType.Should().Be(typeof(uint));

            var callbackType = parameters[1].ParameterType;
            callbackType.GetCustomAttribute<UnmanagedFunctionPointerAttribute>()!
                .CallingConvention.Should().Be(CallingConvention.StdCall);

            var invoke = callbackType.GetMethod("Invoke")!;
            invoke.ReturnType.Should().Be(typeof(void));
            invoke.GetParameters().Select(p => p.ParameterType)
                .Should().Equal(new[] { typeof(int), typeof(IntPtr), typeof(uint) },
                    "CanNotifyDelegate(int handle, IntPtr context, uint notifyEvent)");
        }

        [Fact]
        public void Kvaser_CustomIoctlImports_UsePointerWidthSafeSignatures()
        {
            // canIoCtl(int, unsigned int, void*, unsigned int)：buflen 必须由调用方显式给出。
            var ioctl = NativeMethod(typeof(KvaserCanService), "canIoCtlNative");
            Import(ioctl).Value.Should().Be("canlib32.dll");
            Import(ioctl).EntryPoint.Should().Be("canIoCtl");
            ioctl.ReturnType.Should().Be(typeof(int));
            ioctl.GetParameters().Select(p => p.ParameterType).Should().Equal(
                typeof(int), typeof(uint), typeof(int).MakeByRefType(), typeof(uint));

            // GET_EVENTHANDLE 输出的是指针宽度的 HANDLE，不能用 32 位 int 承载。
            var eventHandle = NativeMethod(typeof(KvaserCanService), "canIoCtlGetEventHandleNative");
            Import(eventHandle).EntryPoint.Should().Be("canIoCtl");
            eventHandle.GetParameters()[2].ParameterType.Should().Be(
                typeof(IntPtr).MakeByRefType(),
                "64 位进程下 HANDLE 必须用 IntPtr 封送，否则高 32 位被截断");

            // 错误计数：三个 out int。
            var counters = NativeMethod(typeof(KvaserCanService), "canReadErrorCountersNative");
            Import(counters).Value.Should().Be("canlib32.dll");
            Import(counters).EntryPoint.Should().Be("canReadErrorCounters");
            counters.GetParameters().Select(p => p.ParameterType).Should().Equal(
                typeof(int), typeof(int).MakeByRefType(),
                typeof(int).MakeByRefType(), typeof(int).MakeByRefType());

            // 原生事件句柄只允许 WaitForSingleObject 等待，句柄必须是 IntPtr。
            var wait = NativeMethod(typeof(KvaserCanService), "WaitForSingleObject");
            Import(wait).Value.Should().Be("kernel32.dll");
            wait.ReturnType.Should().Be(typeof(uint));
            wait.GetParameters().Select(p => p.ParameterType).Should().Equal(typeof(IntPtr), typeof(uint));
        }
    }
}
