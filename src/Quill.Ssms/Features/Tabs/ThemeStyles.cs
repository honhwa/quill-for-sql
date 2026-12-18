using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Markup;

namespace Quill.Ssms.Features.Tabs
{
    /// <summary>
    /// Themes a Quill window in <see cref="TabTheme"/>'s colors: the colors under the resource keys the styles here
    /// use (Bg.Input, Fg.Default, ...), styles for the controls the windows share (buttons, combo boxes, check boxes,
    /// lists with column headers, context menus, scroll bars, tooltips; keyed: Field for a text box, Row for a list row, Chip for an
    /// on/off option), the system colors that default templates read (a label's text), and a dark title bar when
    /// dark. A window adds styles of its own on top, with the same keys.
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
            <Trigger Property='IsEnabled' Value='False'><Setter Property='Opacity' Value='0.5' /></Trigger>
          </ControlTemplate.Triggers>
        </ControlTemplate>
      </Setter.Value>
    </Setter>
  </Style>
  <Style TargetType='Button'>
    <Setter Property='Foreground' Value='{DynamicResource Fg.Default}' />
    <Setter Property='Background' Value='{DynamicResource Bg.Header}' />
    <Setter Property='BorderBrush' Value='{DynamicResource Border.Input}' />
    <Setter Property='BorderThickness' Value='1' />
    <Setter Property='MinHeight' Value='26' />
    <Setter Property='Template'>
      <Setter.Value>
        <ControlTemplate TargetType='Button'>
          <Border x:Name='Bd' Background='{TemplateBinding Background}' BorderBrush='{TemplateBinding BorderBrush}' BorderThickness='{TemplateBinding BorderThickness}'
                  CornerRadius='3' Padding='{TemplateBinding Padding}' SnapsToDevicePixels='True'>
            <ContentPresenter HorizontalAlignment='Center' VerticalAlignment='Center' RecognizesAccessKey='True' />
          </Border>
          <ControlTemplate.Triggers>
            <Trigger Property='IsMouseOver' Value='True'>
              <Setter TargetName='Bd' Property='Background' Value='{DynamicResource Bg.Hover}' />
              <Setter TargetName='Bd' Property='BorderBrush' Value='{DynamicResource Fg.Faint}' />
            </Trigger>
            <Trigger Property='IsPressed' Value='True'><Setter TargetName='Bd' Property='Background' Value='{DynamicResource Bg.Selected}' /></Trigger>
            <Trigger Property='IsKeyboardFocused' Value='True'><Setter TargetName='Bd' Property='BorderBrush' Value='{DynamicResource Border.Focus}' /></Trigger>
            <Trigger Property='IsEnabled' Value='False'>
              <Setter Property='Foreground' Value='{DynamicResource Fg.Faint}' />
              <Setter TargetName='Bd' Property='Background' Value='Transparent' />
            </Trigger>
          </ControlTemplate.Triggers>
        </ControlTemplate>
      </Setter.Value>
    </Setter>
  </Style>
  <Style x:Key='Primary' TargetType='Button'>
    <Setter Property='Foreground' Value='{DynamicResource Fg.OnAccent}' />
    <Setter Property='Background' Value='{DynamicResource Accent}' />
    <Setter Property='BorderBrush' Value='{DynamicResource Accent}' />
    <Setter Property='BorderThickness' Value='1' />
    <Setter Property='MinHeight' Value='26' />
    <Setter Property='Cursor' Value='Hand' />
    <Setter Property='Template'>
      <Setter.Value>
        <ControlTemplate TargetType='Button'>
          <Grid SnapsToDevicePixels='True'>
            <Border x:Name='Bd' Background='{TemplateBinding Background}' BorderBrush='{TemplateBinding BorderBrush}' BorderThickness='{TemplateBinding BorderThickness}' CornerRadius='3' />
            <Border x:Name='Shade' Background='White' Opacity='0' CornerRadius='3' />
            <ContentPresenter Margin='{TemplateBinding Padding}' HorizontalAlignment='Center' VerticalAlignment='Center' RecognizesAccessKey='True' />
          </Grid>
          <ControlTemplate.Triggers>
            <Trigger Property='IsMouseOver' Value='True'><Setter TargetName='Shade' Property='Opacity' Value='0.14' /></Trigger>
            <Trigger Property='IsPressed' Value='True'>
              <Setter TargetName='Shade' Property='Background' Value='Black' />
              <Setter TargetName='Shade' Property='Opacity' Value='0.14' />
            </Trigger>
            <Trigger Property='IsKeyboardFocused' Value='True'><Setter TargetName='Bd' Property='BorderBrush' Value='{DynamicResource Fg.Default}' /></Trigger>
            <Trigger Property='IsEnabled' Value='False'>
              <Setter Property='Foreground' Value='{DynamicResource Fg.Faint}' />
              <Setter TargetName='Bd' Property='Background' Value='Transparent' />
              <Setter TargetName='Bd' Property='BorderBrush' Value='{DynamicResource Border.Input}' />
            </Trigger>
          </ControlTemplate.Triggers>
        </ControlTemplate>
      </Setter.Value>
    </Setter>
  </Style>
  <Style x:Key='Field' TargetType='TextBox'>
    <Setter Property='Foreground' Value='{DynamicResource Fg.Default}' />
    <Setter Property='Background' Value='{DynamicResource Bg.Input}' />
    <Setter Property='BorderBrush' Value='{DynamicResource Border.Input}' />
    <Setter Property='CaretBrush' Value='{DynamicResource Fg.Default}' />
    <Setter Property='SelectionBrush' Value='{DynamicResource Border.Focus}' />
    <Setter Property='BorderThickness' Value='1' />
    <Setter Property='Padding' Value='4,0' />
    <Setter Property='MinHeight' Value='26' />
    <Setter Property='VerticalContentAlignment' Value='Center' />
    <Setter Property='Template'>
      <Setter.Value>
        <ControlTemplate TargetType='TextBox'>
          <Border x:Name='Bd' Background='{TemplateBinding Background}' BorderBrush='{TemplateBinding BorderBrush}' BorderThickness='{TemplateBinding BorderThickness}'
                  CornerRadius='3' SnapsToDevicePixels='True'>
            <ScrollViewer x:Name='PART_ContentHost' Margin='{TemplateBinding Padding}' VerticalAlignment='{TemplateBinding VerticalContentAlignment}' />
          </Border>
          <ControlTemplate.Triggers>
            <Trigger Property='IsMouseOver' Value='True'><Setter TargetName='Bd' Property='BorderBrush' Value='{DynamicResource Fg.Faint}' /></Trigger>
            <Trigger Property='IsKeyboardFocused' Value='True'><Setter TargetName='Bd' Property='BorderBrush' Value='{DynamicResource Border.Focus}' /></Trigger>
          </ControlTemplate.Triggers>
        </ControlTemplate>
      </Setter.Value>
    </Setter>
  </Style>
  <Style TargetType='ListView'>
    <Setter Property='Foreground' Value='{DynamicResource Fg.Default}' />
    <Setter Property='Background' Value='{DynamicResource Bg.Input}' />
    <Setter Property='BorderBrush' Value='{DynamicResource Border.Input}' />
  </Style>
  <!-- The list's scroll viewer: the default draws white lines in the scroll bars' corner. -->
  <Style x:Key='{x:Static GridView.GridViewScrollViewerStyleKey}' TargetType='ScrollViewer'>
    <Setter Property='Focusable' Value='False' />
    <Setter Property='Template'>
      <Setter.Value>
        <ControlTemplate TargetType='ScrollViewer'>
          <Grid Background='{TemplateBinding Background}' SnapsToDevicePixels='True'>
            <Grid.ColumnDefinitions><ColumnDefinition Width='*' /><ColumnDefinition Width='Auto' /></Grid.ColumnDefinitions>
            <Grid.RowDefinitions><RowDefinition Height='*' /><RowDefinition Height='Auto' /></Grid.RowDefinitions>
            <DockPanel Margin='{TemplateBinding Padding}'>
              <ScrollViewer DockPanel.Dock='Top' HorizontalScrollBarVisibility='Hidden' VerticalScrollBarVisibility='Hidden' Focusable='False'>
                <GridViewHeaderRowPresenter SnapsToDevicePixels='{TemplateBinding SnapsToDevicePixels}'
                    Columns='{Binding TemplatedParent.View.Columns, RelativeSource={RelativeSource TemplatedParent}}'
                    ColumnHeaderContainerStyle='{Binding TemplatedParent.View.ColumnHeaderContainerStyle, RelativeSource={RelativeSource TemplatedParent}}'
                    ColumnHeaderTemplate='{Binding TemplatedParent.View.ColumnHeaderTemplate, RelativeSource={RelativeSource TemplatedParent}}'
                    ColumnHeaderTemplateSelector='{Binding TemplatedParent.View.ColumnHeaderTemplateSelector, RelativeSource={RelativeSource TemplatedParent}}'
                    ColumnHeaderStringFormat='{Binding TemplatedParent.View.ColumnHeaderStringFormat, RelativeSource={RelativeSource TemplatedParent}}'
                    AllowsColumnReorder='{Binding TemplatedParent.View.AllowsColumnReorder, RelativeSource={RelativeSource TemplatedParent}}'
                    ColumnHeaderContextMenu='{Binding TemplatedParent.View.ColumnHeaderContextMenu, RelativeSource={RelativeSource TemplatedParent}}'
                    ColumnHeaderToolTip='{Binding TemplatedParent.View.ColumnHeaderToolTip, RelativeSource={RelativeSource TemplatedParent}}' />
              </ScrollViewer>
              <ScrollContentPresenter x:Name='PART_ScrollContentPresenter' KeyboardNavigation.DirectionalNavigation='Local'
                  CanContentScroll='{TemplateBinding CanContentScroll}' CanHorizontallyScroll='False' CanVerticallyScroll='False' />
            </DockPanel>
            <ScrollBar x:Name='PART_HorizontalScrollBar' Grid.Row='1' Orientation='Horizontal' Cursor='Arrow'
                Maximum='{TemplateBinding ScrollableWidth}' ViewportSize='{TemplateBinding ViewportWidth}' Value='{TemplateBinding HorizontalOffset}'
                Visibility='{TemplateBinding ComputedHorizontalScrollBarVisibility}' />
            <ScrollBar x:Name='PART_VerticalScrollBar' Grid.Column='1' Cursor='Arrow'
                Maximum='{TemplateBinding ScrollableHeight}' ViewportSize='{TemplateBinding ViewportHeight}' Value='{TemplateBinding VerticalOffset}'
                Visibility='{TemplateBinding ComputedVerticalScrollBarVisibility}' />
          </Grid>
        </ControlTemplate>
      </Setter.Value>
    </Setter>
  </Style>
  <Style TargetType='GridViewColumnHeader'>
    <Setter Property='Foreground' Value='{DynamicResource Fg.Muted}' />
    <Setter Property='Background' Value='{DynamicResource Bg.Header}' />
    <Setter Property='HorizontalContentAlignment' Value='Left' />
    <Setter Property='Padding' Value='7,4' />
    <Setter Property='Template'>
      <Setter.Value>
        <ControlTemplate TargetType='GridViewColumnHeader'>
          <Grid>
            <Border x:Name='Bd' Background='{TemplateBinding Background}' BorderBrush='{DynamicResource Border.Input}' BorderThickness='0,0,1,1' Padding='{TemplateBinding Padding}'>
              <ContentPresenter HorizontalAlignment='{TemplateBinding HorizontalContentAlignment}' VerticalAlignment='Center' RecognizesAccessKey='True' />
            </Border>
            <Thumb x:Name='PART_HeaderGripper' HorizontalAlignment='Right' Width='8' Margin='0,0,-4,0'>
              <Thumb.Template><ControlTemplate TargetType='Thumb'><Border Background='Transparent' /></ControlTemplate></Thumb.Template>
            </Thumb>
          </Grid>
          <ControlTemplate.Triggers>
            <Trigger Property='Role' Value='Padding'>
              <Setter TargetName='Bd' Property='BorderThickness' Value='0,0,0,1' />
              <Setter TargetName='PART_HeaderGripper' Property='Visibility' Value='Collapsed' />
            </Trigger>
            <Trigger Property='Role' Value='Floating'><Setter TargetName='Bd' Property='Opacity' Value='0.8' /></Trigger>
          </ControlTemplate.Triggers>
        </ControlTemplate>
      </Setter.Value>
    </Setter>
  </Style>
  <Style x:Key='Row' TargetType='ListViewItem'>
    <Setter Property='Foreground' Value='{DynamicResource Fg.Default}' />
    <Setter Property='Padding' Value='0,3' />
    <Setter Property='Template'>
      <Setter.Value>
        <ControlTemplate TargetType='ListViewItem'>
          <Border x:Name='Bd' Background='Transparent' Padding='{TemplateBinding Padding}' SnapsToDevicePixels='True'>
            <GridViewRowPresenter Columns='{TemplateBinding GridView.ColumnCollection}' Content='{TemplateBinding Content}' VerticalAlignment='Center' />
          </Border>
          <ControlTemplate.Triggers>
            <Trigger Property='IsMouseOver' Value='True'><Setter TargetName='Bd' Property='Background' Value='{DynamicResource Bg.Hover}' /></Trigger>
            <Trigger Property='IsSelected' Value='True'><Setter TargetName='Bd' Property='Background' Value='{DynamicResource Bg.Selected}' /></Trigger>
          </ControlTemplate.Triggers>
        </ControlTemplate>
      </Setter.Value>
    </Setter>
  </Style>
  <Style TargetType='CheckBox'>
    <Setter Property='Foreground' Value='{DynamicResource Fg.Default}' />
    <Setter Property='Cursor' Value='Hand' />
    <Setter Property='Template'>
      <Setter.Value>
        <ControlTemplate TargetType='CheckBox'>
          <StackPanel Orientation='Horizontal' Background='Transparent'>
            <Border x:Name='Box' Width='15' Height='15' CornerRadius='3' BorderThickness='1' VerticalAlignment='Center'
                    Background='{DynamicResource Bg.Input}' BorderBrush='{DynamicResource Fg.Faint}'>
              <Grid>
                <Path x:Name='Tick' Data='M 3,7.5 L 6,10.5 L 12,4' Stroke='{DynamicResource Fg.OnAccent}' StrokeThickness='1.7' Visibility='Collapsed' />
                <Rectangle x:Name='Dash' Width='7' Height='1.7' Fill='{DynamicResource Fg.OnAccent}' Visibility='Collapsed' />
              </Grid>
            </Border>
            <ContentPresenter x:Name='Text' Margin='7,0,0,0' VerticalAlignment='Center' RecognizesAccessKey='True' />
          </StackPanel>
          <ControlTemplate.Triggers>
            <Trigger Property='IsChecked' Value='True'>
              <Setter TargetName='Box' Property='Background' Value='{DynamicResource Accent}' />
              <Setter TargetName='Box' Property='BorderBrush' Value='{DynamicResource Accent}' />
              <Setter TargetName='Tick' Property='Visibility' Value='Visible' />
            </Trigger>
            <Trigger Property='IsChecked' Value='{x:Null}'>
              <Setter TargetName='Box' Property='Background' Value='{DynamicResource Accent}' />
              <Setter TargetName='Box' Property='BorderBrush' Value='{DynamicResource Accent}' />
              <Setter TargetName='Dash' Property='Visibility' Value='Visible' />
            </Trigger>
            <Trigger Property='IsMouseOver' Value='True'><Setter TargetName='Box' Property='BorderBrush' Value='{DynamicResource Border.Focus}' /></Trigger>
            <Trigger Property='Content' Value='{x:Null}'><Setter TargetName='Text' Property='Margin' Value='0' /></Trigger>
            <Trigger Property='IsEnabled' Value='False'><Setter Property='Opacity' Value='0.5' /></Trigger>
          </ControlTemplate.Triggers>
        </ControlTemplate>
      </Setter.Value>
    </Setter>
  </Style>
  <!-- An on/off option that reads as a word: Match case, Whole word, Names... -->
  <Style x:Key='Chip' TargetType='ToggleButton'>
    <Setter Property='Foreground' Value='{DynamicResource Fg.Muted}' />
    <Setter Property='Background' Value='Transparent' />
    <Setter Property='BorderBrush' Value='{DynamicResource Border.Input}' />
    <Setter Property='Padding' Value='9,3' />
    <Setter Property='MinHeight' Value='26' />
    <Setter Property='Cursor' Value='Hand' />
    <Setter Property='Template'>
      <Setter.Value>
        <ControlTemplate TargetType='ToggleButton'>
          <Border x:Name='Bd' Background='{TemplateBinding Background}' BorderBrush='{TemplateBinding BorderBrush}' BorderThickness='1' CornerRadius='13'
                  Padding='{TemplateBinding Padding}' SnapsToDevicePixels='True'>
            <ContentPresenter HorizontalAlignment='Center' VerticalAlignment='Center' RecognizesAccessKey='True' />
          </Border>
          <ControlTemplate.Triggers>
            <Trigger Property='IsMouseOver' Value='True'><Setter TargetName='Bd' Property='Background' Value='{DynamicResource Bg.Hover}' /></Trigger>
            <Trigger Property='IsChecked' Value='True'>
              <Setter TargetName='Bd' Property='Background' Value='{DynamicResource Bg.Selected}' />
              <Setter TargetName='Bd' Property='BorderBrush' Value='{DynamicResource Border.Focus}' />
              <Setter Property='Foreground' Value='{DynamicResource Fg.Default}' />
            </Trigger>
            <Trigger Property='IsKeyboardFocused' Value='True'><Setter TargetName='Bd' Property='BorderBrush' Value='{DynamicResource Border.Focus}' /></Trigger>
          </ControlTemplate.Triggers>
        </ControlTemplate>
      </Setter.Value>
    </Setter>
  </Style>
  <Style TargetType='ContextMenu'>
    <Setter Property='Foreground' Value='{DynamicResource Fg.Default}' />
    <Setter Property='HasDropShadow' Value='False' />
    <Setter Property='Template'>
      <Setter.Value>
        <ControlTemplate TargetType='ContextMenu'>
          <Border Background='{DynamicResource Bg.Popup}' BorderBrush='{DynamicResource Border.Input}' BorderThickness='1' CornerRadius='4' Padding='3'>
            <StackPanel IsItemsHost='True' KeyboardNavigation.DirectionalNavigation='Cycle' />
          </Border>
        </ControlTemplate>
      </Setter.Value>
    </Setter>
  </Style>
  <Style TargetType='MenuItem'>
    <Setter Property='Foreground' Value='{DynamicResource Fg.Default}' />
    <Setter Property='Template'>
      <Setter.Value>
        <ControlTemplate TargetType='MenuItem'>
          <Border x:Name='Bd' Background='Transparent' CornerRadius='3' Padding='10,5,12,5' MinWidth='200'>
            <DockPanel>
              <TextBlock x:Name='Gesture' DockPanel.Dock='Right' Text='{TemplateBinding InputGestureText}' Foreground='{DynamicResource Fg.Muted}' Margin='24,0,0,0' VerticalAlignment='Center' />
              <ContentPresenter ContentSource='Header' RecognizesAccessKey='True' VerticalAlignment='Center' />
            </DockPanel>
          </Border>
          <ControlTemplate.Triggers>
            <Trigger Property='IsHighlighted' Value='True'><Setter TargetName='Bd' Property='Background' Value='{DynamicResource Bg.Hover}' /></Trigger>
            <Trigger Property='IsEnabled' Value='False'>
              <Setter Property='Foreground' Value='{DynamicResource Fg.Faint}' />
              <Setter TargetName='Gesture' Property='Foreground' Value='{DynamicResource Fg.Faint}' />
            </Trigger>
          </ControlTemplate.Triggers>
        </ControlTemplate>
      </Setter.Value>
    </Setter>
  </Style>
  <Style x:Key='{x:Static MenuItem.SeparatorStyleKey}' TargetType='Separator'>
    <Setter Property='Template'>
      <Setter.Value>
        <ControlTemplate TargetType='Separator'>
          <Border Height='1' Margin='6,4' Background='{DynamicResource Border.Input}' />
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

        /// <summary>A chevron (left or right) drawn at a readable size, in <paramref name="owner"/>'s text color.</summary>
        public static FrameworkElement Chevron(bool left, System.Windows.Controls.Control owner)
        {
            var path = new System.Windows.Shapes.Path
            {
                Data = System.Windows.Media.Geometry.Parse(left ? "M5.5,1 L1,5.5 L5.5,10" : "M1,1 L5.5,5.5 L1,10"),
                StrokeThickness = 1.6,
                StrokeStartLineCap = System.Windows.Media.PenLineCap.Round,
                StrokeEndLineCap = System.Windows.Media.PenLineCap.Round,
                StrokeLineJoin = System.Windows.Media.PenLineJoin.Round,
                Width = 7,
                Height = 11,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            };
            path.SetBinding(System.Windows.Shapes.Shape.StrokeProperty, new System.Windows.Data.Binding("Foreground") { Source = owner });
            return path;
        }

        /// <summary>Themes <paramref name="window"/> (call before its content is built).</summary>
        public static void Apply(Window window, TabTheme t)
        {
            window.Background = t.Window;
            window.Foreground = t.Text;
            Fill(window.Resources, t);
            TitleBar(window, t);
        }

        /// <summary>Only the title bar, for a window that colors its own content (call before it is shown).</summary>
        public static void TitleBar(Window window, TabTheme t)
        {
            if (t.Dark) window.SourceInitialized += (s, e) => DarkTitleBar(window);
        }

        /// <summary>
        /// The colors and styles, for what is not in a window's tree and so does not find its resources (a context
        /// menu built in code: give it its own).
        /// </summary>
        public static void Fill(ResourceDictionary r, TabTheme t)
        {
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
            r["Fg.OnAccent"] = t.OnAccent;
            r["Accent"] = t.Accent;
            r["Bg.Match"] = t.Match;
            r["Scroll.Thumb"] = t.Faint;
            r["Scroll.ThumbHover"] = t.Muted;
            // Default templates that read the system colors follow the theme too.
            r[SystemColors.ControlBrushKey] = t.Window;
            r[SystemColors.WindowBrushKey] = t.Input;
            r[SystemColors.ControlTextBrushKey] = t.Text;
            r[SystemColors.WindowTextBrushKey] = t.Text;
            r[SystemColors.GrayTextBrushKey] = t.Faint;
            r.MergedDictionaries.Add((ResourceDictionary)XamlReader.Parse(Xaml));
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
