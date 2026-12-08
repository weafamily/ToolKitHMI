using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;
using Allinone.Services.Can.Abstractions;
using FluentAssertions;
using Xunit;

namespace Allinone.Tests.Services
{
    /// <summary>
    /// 跨驱动波特率契约回归测试。
    /// <para>
    /// 契约：<see cref="ICanService.GetBaudrateInfos"/> 返回的 <c>CanBaudrateInfo.RealValue</c>
    /// 对所有驱动统一为 bps 正数，且与 DisplayName（如 "500K"）的数量级一致；
    /// 驱动 SDK 的原生哨兵值（如 Kvaser canBITRATE_500K = -2）只允许存在于驱动适配层内部。
    /// </para>
    /// <para>
    /// 驱动清单由反射发现（Allinone 程序集中全部非抽象 ICanService 实现），
    /// 新增驱动自动纳入，无需维护硬编码列表。
    /// 背景：Kvaser 曾把 canlib 负值预置常量放进 RealValue，导致统计栏显示 "-2bit/s"。
    /// </para>
    /// </summary>
    public class CanBaudrateContractTests
    {
        /// <summary>默认矩阵：排除需要原生硬件的驱动，避免以“提前 return”伪装通过。</summary>
        public static IEnumerable<object[]> DriverTypes() =>
            AllDriverTypes()
                .Where(t => !NativeCanTestGate.ShouldSkip(t))
                .Select(t => new object[] { t });

        /// <summary>全部驱动（含原生），供门禁自检使用。</summary>
        public static IEnumerable<Type> AllDriverTypes() =>
            typeof(ICanService).Assembly
                .GetTypes()
                .Where(t => t.IsClass && !t.IsAbstract && typeof(ICanService).IsAssignableFrom(t))
                .OrderBy(t => t.Name);

        [Fact]
        public void DriverDiscovery_IncludesAtLeastKvaserAndTosun()
        {
            var names = AllDriverTypes().Select(t => t.Name).ToList();
            names.Should().Contain(n => n.Contains("Kvaser", StringComparison.OrdinalIgnoreCase));
            names.Should().Contain(n => n.Contains("Tosun", StringComparison.OrdinalIgnoreCase));
        }

        [Fact]
        public void DriverMatrix_ExcludesNativeDriversUnlessGateEnabled()
        {
            var matrix = DriverTypes().Select(row => (Type)row[0]).ToList();

            if (NativeCanTestGate.Enabled)
            {
                matrix.Should().BeEquivalentTo(AllDriverTypes());
                return;
            }

            matrix.Should().NotContain(t => NativeCanTestGate.IsNative(t),
                "原生驱动默认必须从矩阵中排除，不能以提前 return 伪装通过");
            matrix.Should().NotBeEmpty("默认矩阵至少应保留虚拟/空对象驱动");
        }

        [Theory]
        [MemberData(nameof(DriverTypes))]
        public void GetBaudrateInfos_AllDrivers_ExposeCanonicalBps(Type driverType)
        {
            var (service, ownsInstance) = CreateDriver(driverType);
            try
            {
                VerifyRates(service, driverType, isCanFd: false);
                VerifyRates(service, driverType, isCanFd: true);
            }
            finally
            {
                if (ownsInstance)
                    service.Dispose();
            }
        }

        private static void VerifyRates(ICanService service, Type driverType, bool isCanFd)
        {
            var rates = service.GetBaudrateInfos(isCanFd);
            rates.Should().NotBeNull();

            foreach (var rate in rates)
            {
                rate.DisplayName.Should().NotBeNullOrWhiteSpace();

                rate.RealValue.Should().BePositive(
                    $"{driverType.Name} 的 {rate.DisplayName} 必须以正数 bps 暴露（驱动原生负值哨兵不得泄漏到 UI/配置）");
                rate.RealValue.Should().Be(ParseDisplayNameToBps(rate.DisplayName),
                    $"{driverType.Name} 的 {rate.DisplayName} 与 RealValue 数量级必须一致");
            }
        }

        /// <summary>按下拉框显示名（"100K"/"500K"/"1M"/"2M"/"4M"）解析规范 bps。</summary>
        private static int ParseDisplayNameToBps(string displayName)
        {
            var match = Regex.Match(displayName, @"^(\d+(?:\.\d+)?)\s*([KkMm])$");
            match.Success.Should().BeTrue(
                $"DisplayName 需为 \"500K\"/\"2M\" 形式的速率标签，实际为 \"{displayName}\"；如驱动采用其他格式，请同步扩展本契约测试");

            var multiplier = match.Groups[2].Value.ToUpperInvariant() == "M" ? 1_000_000 : 1_000;
            var value = decimal.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture) * multiplier;
            return (int)value;
        }

        /// <summary>
        /// 创建驱动实例：优先静态单例 Instance（Null Object 模式），否则公共无参构造。
        /// ownsInstance 用于只释放自建实例，静态单例的生命周期归实现方管理。
        /// </summary>
        private static (ICanService service, bool ownsInstance) CreateDriver(Type driverType)
        {
            var instanceField = driverType.GetField("Instance", BindingFlags.Public | BindingFlags.Static);
            if (instanceField?.GetValue(null) is ICanService singleton)
                return (singleton, false);

            var ctor = driverType.GetConstructor(Type.EmptyTypes);
            if (ctor != null)
                return ((ICanService)ctor.Invoke(null), true);

            throw new InvalidOperationException(
                $"驱动 {driverType.FullName} 无法实例化（缺少公共无参构造或静态 Instance），" +
                "请扩展跨驱动波特率契约测试的构造方式");
        }
    }
}
