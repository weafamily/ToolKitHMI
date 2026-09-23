using System;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using Allinone.Models.Input;
using Allinone.Models.Output;
using Allinone.Tests.TestInfrastructure;
using FluentAssertions;
using Xunit;

namespace Allinone.Tests.Styles
{
    /// <summary>
    /// 卡片样式资源字典的「资源值类型 ↔ 目标属性类型」契约回归测试。
    /// <para>
    /// 回归背景：<c>InputDataCardStyles.xaml</c> 的 <c>CardBorderThickness</c> 曾声明为 <c>sys:Double</c>，
    /// 却被 Setter 用于 <see cref="Border.BorderThickness"/>（<see cref="Thickness"/> 类型）。
    /// <c>StaticResource</c> 不做类型转换，故样式首次应用到 <see cref="Border"/> 时抛
    /// <see cref="InvalidOperationException"/>（「"2" 不是属性"BorderThickness"的有效值」），
    /// 表现为打开 InputDataView 时弹全局错误框、卡片区渲染中断。
    /// </para>
    /// <para>
    /// 本测试覆盖两层：资源键的类型契约（防止再次把 Thickness/double/CornerRadius 混用），
    /// 以及样式真正应用到元素后由 <c>DataTrigger</c> 切换冻结画刷的端到端行为。
    /// </para>
    /// </summary>
    [Collection("WpfDispatcher")]
    public class DataCardStyleResourceTests
    {
        /// <summary>Input 卡片样式字典（BAML 资源）的 pack URI。</summary>
        private const string InputStylesUri =
            "pack://application:,,,/Allinone;component/Styles/InputDataCardStyles.xaml";

        /// <summary>Output 卡片样式字典（BAML 资源）的 pack URI。</summary>
        private const string OutputStylesUri =
            "pack://application:,,,/Allinone;component/Styles/OutputDataCardStyles.xaml";

        /// <summary>Input 字典中目标属性为 Thickness 的资源键。</summary>
        public static TheoryData<string> ThicknessKeys => new()
        {
            "CardBorderThickness",
            "CardMargin",
            "CardPagePadding",
            "CardContentMargin",
            "CardRowMargin",
            "CardStatusDotMargin",
        };

        /// <summary>Input 字典中目标属性为 double 的资源键。</summary>
        public static TheoryData<string> DoubleKeys => new()
        {
            "CardWidth",
            "CardMinHeight",
            "CardTextMaxWidth",
            "CardSubTitleFontSize",
            "CardValueFontSize",
            "CardEnumIdFontSize",
            "CardStatusDotSize",
        };

        [Theory]
        [MemberData(nameof(ThicknessKeys))]
        public async Task InputStyles_ThicknessTypedKeys_AreThickness(string key)
        {
            // Arrange
            var styles = await LoadAsync(InputStylesUri);

            // Act
            var value = styles[key];

            // Assert
            value.Should().BeOfType<Thickness>(
                $"{key} 被 Thickness 类型属性消费，StaticResource 不做类型转换");
        }

        [Theory]
        [MemberData(nameof(DoubleKeys))]
        public async Task InputStyles_DoubleTypedKeys_AreDouble(string key)
        {
            // Arrange
            var styles = await LoadAsync(InputStylesUri);

            // Act
            var value = styles[key];

            // Assert
            value.Should().BeOfType<double>();
        }

        [Fact]
        public async Task InputStyles_CardCornerRadius_IsCornerRadius()
        {
            // Arrange
            var styles = await LoadAsync(InputStylesUri);

            // Act
            var value = styles["CardCornerRadius"];

            // Assert
            value.Should().BeOfType<CornerRadius>();
        }

        [Fact]
        public async Task DataCardBorderStyle_AppliedToBorder_AppliesThicknessAndSwitchesBorderBrushByIsRunning()
        {
            await DispatcherHelper.InvokeAsync(() =>
            {
                // Arrange（元素与画刷均为 DispatcherObject，必须在 UI 线程构造）
                var styles = Load(InputStylesUri);
                var style = (Style)styles["DataCardBorderStyle"];
                var activeBrush = (SolidColorBrush)styles["CardActiveBrush"];
                var idleBrush = (SolidColorBrush)styles["CardBorderIdleBrush"];
                var card = new InputDataCardModel { IsRunning = false };

                // Act
                var border = new Border { DataContext = card, Style = style };

                // Assert：回归点——BorderThickness 必须成功落到 Thickness（修复前此处抛 InvalidOperationException）
                border.BorderThickness.Should().Be(new Thickness(2));
                border.BorderBrush.Should().BeSameAs(idleBrush);

                // Act：IsRunning 变化经 DataTrigger 切换边框画刷（外观不下沉到 Model）
                card.IsRunning = true;

                // Assert
                border.BorderBrush.Should().BeSameAs(activeBrush);
                activeBrush.IsFrozen.Should().BeTrue();
            });
        }

        [Fact]
        public async Task OutputDataCardStyle_AppliedToBorder_AppliesThicknessAndSwitchesBorderBrushByIsRunning()
        {
            await DispatcherHelper.InvokeAsync(() =>
            {
                // Arrange
                var styles = Load(OutputStylesUri);
                var style = (Style)styles["OutputDataCardBorderStyle"];
                var activeBrush = (SolidColorBrush)styles["OutputCardActiveBrush"];
                var idleBrush = (SolidColorBrush)styles["OutputCardBorderIdleBrush"];
                var card = new OutputDataCardModel { IsRunning = false };

                // Act
                var border = new Border { DataContext = card, Style = style };

                // Assert
                border.BorderThickness.Should().Be(new Thickness(2));
                border.BorderBrush.Should().BeSameAs(idleBrush);

                // Act
                card.IsRunning = true;

                // Assert
                border.BorderBrush.Should().BeSameAs(activeBrush);
                activeBrush.IsFrozen.Should().BeTrue();
            });
        }

        [Fact]
        public async Task OutputStatusDotStyle_AppliedToEllipse_SwitchesFillByIsSelected()
        {
            await DispatcherHelper.InvokeAsync(() =>
            {
                // Arrange
                var styles = Load(OutputStylesUri);
                var style = (Style)styles["OutputDataCardStatusDotStyle"];
                var activeBrush = (SolidColorBrush)styles["OutputStatusDotActiveBrush"];
                var idleBrush = (SolidColorBrush)styles["OutputStatusDotIdleBrush"];
                var card = new OutputDataCardModel { IsSelected = false };

                // Act
                var dot = new Ellipse { DataContext = card, Style = style };

                // Assert
                dot.Fill.Should().BeSameAs(idleBrush);

                // Act
                card.IsSelected = true;

                // Assert
                dot.Fill.Should().BeSameAs(activeBrush);
            });
        }

        /// <summary>同步加载资源字典；调用方须处于 UI 线程（BAML 加载会创建 DispatcherObject）。</summary>
        private static ResourceDictionary Load(string uri) =>
            new() { Source = new Uri(uri, UriKind.Absolute) };

        /// <summary>在 UI 线程加载资源字典。</summary>
        private static Task<ResourceDictionary> LoadAsync(string uri) =>
            DispatcherHelper.InvokeAsync(() => Load(uri));
    }
}