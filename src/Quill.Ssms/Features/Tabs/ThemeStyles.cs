using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Markup;

namespace Quill.Ssms.Features.Tabs
{
    /// <summary>
    /// Themes a Quill window in <see cref="TabTheme"/>'s colors: the colors under the resource keys the styles here
    /// use (Bg.Input, Fg.Default, ...), styles for the controls more than one window uses (combo boxes, scroll bars,
    /// tooltips), the system colors that default templates read (a scroll viewer's corner, a label's text), and a
    /// dark title bar when dark. A window adds styles of its own on top, with the same keys.
    /// </summary>
    internal static class ThemeStyles
    {
        private const string Xaml = @"
<ResourceDictionary xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml'>
  <ControlTemplate x:Key='ComboToggle' TargetType='ToggleButton'>
    <Border x:Name='Bd' Background='{DynamicResource Bg.Input}' BorderBrush='{DynamicResource Border.Input}' BorderThickness='1' CornerRadius='3' SnapsToDevicePixels='True'>
      <Path Data='M 0,0 L 4,4 L 8,0' Stroke='{DynamicResource Fg.Muted}' StrokeThickness='1.4' HorizontalAlignment='Right' VerticalAlignment='Center' Margin='0,1,8,0' />
    </Border>
    <ControlTemplate.Triggers>
      <Trigger Property='IsMouseOver' Value='True'><Setter TargetName='Bd' Property='BorderBrush' Value='{DynamicResource Fg.Faint}' /></Trigger>
      <Trigger Property='IsChecked' Value='True'><Setter TargetName='Bd' Property='BorderBrush' Value='{DynamicResource Border.Focus}' /></Trigger>
    </ControlTemplate.Triggers>
  </ControlTemplate>
  <Style TargetType='ComboBox'>
    <Setter Property='Foreground' Value='{DynamicResource Fg.Default}' />
    <Setter Property='MinHeight' Value='26' />
    <Setter Property='Template'>
      <Setter.Value>
        <ControlTemplate TargetType='ComboBox'>
          <Grid SnapsToDevicePixels='True'>
            <ToggleButton Template='{StaticResource ComboToggle}' Focusable='False' ClickMode='Press'
                          IsChecked='{Binding IsDropDownOpen, Mode=TwoWay, RelativeSource={RelativeSource TemplatedParent}}' />
            <ContentPresenter x:Name='Selection' Margin='8,0,22,0' VerticalAlignment='Center' IsHitTestVisible='False'
                              Content='{TemplateBinding SelectionBoxItem}' ContentTemplate='{TemplateBinding SelectionBoxItemTemplate}'
                              ContentStringFormat='{TemplateBinding SelectionBoxItemStringFormat}' />
            <TextBox x:Name='PART_EditableTextBox' Margin='1,1,22,1' Padding='4,0,0,0' VerticalContentAlignment='Center' Background='Transparent'
                     BorderThickness='0' Foreground='{TemplateBinding Foreground}' CaretBrush='{TemplateBinding Foreground}'
                     SelectionBrush='{DynamicResource Bg.Selected}' Visibility='Collapsed' />
            <Popup x:Name='PART_Popup' IsOpen='{TemplateBinding IsDropDownOpen}' Placement='Bottom' AllowsTransparency='True' Focusable='False'>
              <Border Background='{DynamicResource Bg.Popup}' BorderBrush='{DynamicResource Border.Input}' BorderThickness='1' CornerRadius='3'
                      MinWidth='{Binding ActualWidth, RelativeSource={RelativeSource TemplatedParent}}' MaxHeight='{TemplateBinding MaxDropDownHeight}' Margin='0,2,0,0' Padding='2'>
                <ScrollViewer CanContentScroll='True'><ItemsPresenter KeyboardNavigation.DirectionalNavigation='Contained' /></ScrollViewer>
              </Border>
            </Popup>
          </Grid>
          <ControlTemplate.Triggers>
            <Trigger Property='IsEditable' Value='True'>
              <Setter TargetName='PART_EditableTextBox' Property='Visibility' Value='Visible' />
              <Setter TargetName='Selection' Property='Visibility' Value='Collapsed' />
            </Trigger>
            <Trigger Property='IsEnabled' Value='False'><Setter Property='Opacity' Value='0.5' /></Trigger>
          </ControlTemplate.Triggers>
        </ControlTemplate>
      </Setter.Value>
    </Setter>
  </Style>
  <Style TargetType='ComboBoxItem'>
    <Setter Property='Foreground' Value='{DynamicResource Fg.Default}' />
    <Setter Property='Padding' Value='7,4' />
    <Setter Property='Template'>
      <Setter.Value>
        <ControlTemplate TargetType='ComboBoxItem'>
          <Border x:Name='Bd' Background='Transparent' CornerRadius='2' Padding='{TemplateBinding Padding}'><ContentPresenter /></Border>
          <ControlTemplate.Triggers>
            <Trigger Property='IsHighlighted' Value='True'><Setter TargetName='Bd' Property='Background' Value='{DynamicResource Bg.Hover}' /></Trigger>
            <Trigger Property='IsSelected' Value='True'><Setter TargetName='Bd' Property='Background' Value='{DynamicResource Bg.Selected}' /></Trigger>
          </ControlTemplate.Triggers>
        </ControlTemplate>
      </Setter.Value>
    </Setter>
  </Style>
  <Style TargetType='ToolTip'>
    <Setter Property='Foreground' Value='{DynamicResource Fg.Default}' />
    <Setter Property='Background' Value='{DynamicResource Bg.Popup}' />
    <Setter Property='BorderBrush' Value='{DynamicResource Border.Input}' />
    <Setter Property='MaxWidth' Value='560' />
    <Setter Property='Template'>
      <Setter.Value>
        <ControlTemplate TargetType='ToolTip'>
          <Border Background='{TemplateBinding Background}' BorderBrush='{TemplateBinding BorderBrush}' BorderThickness='1' CornerRadius='3' Padding='8,5'>
            <ContentPresenter>
              <ContentPresenter.Resources>
                <Style TargetType='TextBlock'><Setter Property='TextWrapping' Value='Wrap' /></Style>
              </ContentPresenter.Resources>
            </ContentPresenter>
          </Border>
        </ControlTemplate>
      </Setter.Value>
    </Setter>
  </Style>
  <Style x:Key='ScrollThumb' TargetType='Thumb'>
    <Setter Property='Template'>
      <Setter.Value>
        <ControlTemplate TargetType='Thumb'>
          <Border x:Name='T' CornerRadius='4' Background='{DynamicResource Scroll.Thumb}' />
          <ControlTemplate.Triggers>
            <Trigger Property='IsMouseOver' Value='True'><Setter TargetName='T' Property='Background' Value='{DynamicResource Scroll.ThumbHover}' /></Trigger>
            <Trigger Property='IsDragging' Value='True'><Setter TargetName='T' Property='Background' Value='{DynamicResource Scroll.ThumbHover}' /></Trigger>
          </ControlTemplate.Triggers>
        </ControlTemplate>
      </Setter.Value>
    </Setter>
  </Style>
  <Style x:Key='ScrollPage' TargetType='RepeatButton'>
    <Setter Property='Focusable' Value='False' />
    <Setter Property='Template'>
      <Setter.Value><ControlTemplate TargetType='RepeatButton'><Border Background='Transparent' /></ControlTemplate></Setter.Value>
    </Setter>
  </Style>
  <Style TargetType='ScrollBar'>
    <Setter Property='Background' Value='Transparent' />
    <Setter Property='Width' Value='10' />
    <Setter Property='MinWidth' Value='10' />
    <Setter Property='Template'>
      <Setter.Value>
        <ControlTemplate TargetType='ScrollBar'>
          <Grid Background='Transparent'>
            <Track x:Name='PART_Track' IsDirectionReversed='True' Margin='2'>
              <Track.DecreaseRepeatButton><RepeatButton Style='{StaticResource ScrollPage}' Command='ScrollBar.PageUpCommand' /></Track.DecreaseRepeatButton>
              <Track.Thumb><Thumb Style='{StaticResource ScrollThumb}' /></Track.Thumb>
              <Track.IncreaseRepeatButton><RepeatButton Style='{StaticResource ScrollPage}' Command='ScrollBar.PageDownCommand' /></Track.IncreaseRepeatButton>
            </Track>
          </Grid>
        </ControlTemplate>
      </Setter.Value>
    </Setter>
    <Style.Triggers>
      <Trigger Property='Orientation' Value='Horizontal'>
        <Setter Property='Width' Value='Auto' />
        <Setter Property='MinWidth' Value='0' />
        <Setter Property='Height' Value='10' />
        <Setter Property='MinHeight' Value='10' />
        <Setter Property='Template'>
          <Setter.Value>
            <ControlTemplate TargetType='ScrollBar'>
              <Grid Background='Transparent'>
                <Track x:Name='PART_Track' IsDirectionReversed='False' Margin='2'>
                  <Track.DecreaseRepeatButton><RepeatButton Style='{StaticResource ScrollPage}' Command='ScrollBar.PageLeftCommand' /></Track.DecreaseRepeatButton>
                  <Track.Thumb><Thumb Style='{StaticResource ScrollThumb}' /></Track.Thumb>
                  <Track.IncreaseRepeatButton><RepeatButton Style='{StaticResource ScrollPage}' Command='ScrollBar.PageRightCommand' /></Track.IncreaseRepeatButton>
                </Track>
              </Grid>
            </ControlTemplate>
          </Setter.Value>
        </Setter>
      </Trigger>
    </Style.Triggers>
  </Style>
</ResourceDictionary>";

        /// <summary>Themes <paramref name="window"/> (call before its content is built).</summary>
        public static void Apply(Window window, TabTheme t)
        {
            window.Background = t.Window;
            window.Foreground = t.Text;
            var r = window.Resources;
            r["Bg.Window"] = t.Window;
            r["Bg.Header"] = t.Header;
            r["Bg.Input"] = t.Input;
            r["Bg.Editor"] = t.Editor;
            r["Bg.Hover"] = t.Hover;
            r["Bg.Selected"] = t.Selected;
            r["Bg.Popup"] = t.Header;
            r["Border.Input"] = t.Border;
            r["Border.Focus"] = t.Accent;
            r["Fg.Default"] = t.Text;
            r["Fg.Muted"] = t.Muted;
            r["Fg.Faint"] = t.Faint;
            r["Scroll.Thumb"] = t.Faint;
            r["Scroll.ThumbHover"] = t.Muted;
            // Default templates that read the system colors follow the theme too.
            r[SystemColors.ControlBrushKey] = t.Window;
            r[SystemColors.WindowBrushKey] = t.Input;
            r[SystemColors.ControlTextBrushKey] = t.Text;
            r[SystemColors.WindowTextBrushKey] = t.Text;
            r[SystemColors.GrayTextBrushKey] = t.Faint;
            r.MergedDictionaries.Add((ResourceDictionary)XamlReader.Parse(Xaml));
            if (t.Dark) window.SourceInitialized += (s, e) => DarkTitleBar(window);
        }

        [DllImport("dwmapi.dll")]
        private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

        /// <summary>A dark title bar (Windows 10 2004 and later; older Windows keeps the standard one).</summary>
        private static void DarkTitleBar(Window window)
        {
            try
            {
                var hwnd = new WindowInteropHelper(window).Handle;
                if (hwnd == IntPtr.Zero) return;
                int on = 1;
                // 20 since Windows 10 20H1, 19 before it.
                if (DwmSetWindowAttribute(hwnd, 20, ref on, sizeof(int)) != 0) DwmSetWindowAttribute(hwnd, 19, ref on, sizeof(int));
            }
            catch (Exception)
            {
                // No dwmapi: the standard title bar is fine.
            }
        }
    }
}
