using System;
using System.Reflection;

namespace ToolKitHMI.Tests.TestInfrastructure;

/// <summary>
/// 通过反射调用 private/internal static 方法的辅助类。
/// 用于测试无法直接访问的纯函数,避免修改生产代码。
/// 性能开销可接受(单元测试不追求极致性能),且每个方法的 MethodInfo 会缓存。
/// </summary>
public static class PrivateMethodInvoker
{
    /// <summary>
    /// 调用指定类型的 private static 方法。
    /// </summary>
    /// <typeparam name="T">方法返回类型</typeparam>
    /// <param name="type">被测类型</param>
    /// <param name="methodName">方法名</param>
    /// <param name="parameters">参数列表</param>
    /// <returns>方法返回值</returns>
    public static T? InvokeStatic<T>(Type type, string methodName, params object?[] parameters)
    {
        var method = type.GetMethod(methodName,
            BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public);
        if (method == null)
            throw new MissingMethodException(type.FullName, methodName);

        var result = method.Invoke(null, parameters);
        return result == null ? default : (T)result;
    }

    /// <summary>
    /// 调用指定类型的 private static 方法(无返回值)。
    /// </summary>
    public static void InvokeStatic(Type type, string methodName, params object?[] parameters)
    {
        var method = type.GetMethod(methodName,
            BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public);
        if (method == null)
            throw new MissingMethodException(type.FullName, methodName);

        method.Invoke(null, parameters);
    }

    /// <summary>
    /// 调用实例的 private 方法。
    /// </summary>
    public static T? InvokeInstance<T>(object instance, string methodName, params object?[] parameters)
    {
        var method = instance.GetType().GetMethod(methodName,
            BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
        if (method == null)
            throw new MissingMethodException(instance.GetType().FullName, methodName);

        var result = method.Invoke(instance, parameters);
        return result == null ? default : (T)result;
    }
}
