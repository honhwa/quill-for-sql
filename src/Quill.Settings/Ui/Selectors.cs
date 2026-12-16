using System.Windows;
using System.Windows.Controls;
using Quill.Settings.Model;

namespace Quill.Settings.Ui
{
    /// <summary>Picks the value editor for an option: a switch, a list, a number, text, a color, a table ...</summary>
    internal sealed class EditorSelector : DataTemplateSelector
    {
        public DataTemplate Bool { get; set; }
        public DataTemplate Enum { get; set; }
        public DataTemplate Indent { get; set; }
        public DataTemplate Int { get; set; }
        public DataTemplate Text { get; set; }
        public DataTemplate WideText { get; set; }
        public DataTemplate List { get; set; }
        public DataTemplate Color { get; set; }
        public DataTemplate Table { get; set; }
        public DataTemplate Code { get; set; }

        public override DataTemplate SelectTemplate(object item, DependencyObject container)
        {
            if (!(item is OptionRow row)) return null;
            if (row.Def.HasChoices) return Enum;
            switch (row.Kind)
            {
                case OptionKind.Bool: return Bool;
                case OptionKind.Indent: return Indent;
                case OptionKind.Int: return Int;
                case OptionKind.Color: return Color;
                case OptionKind.StringList: return List;
                case OptionKind.Table: return Table;
                case OptionKind.Code: return Code;
                default: return row.Def.Wide ? WideText : Text;
            }
        }
    }

    internal sealed class RowSelector : DataTemplateSelector
    {
        public DataTemplate Header { get; set; }
        public DataTemplate Option { get; set; }
        public DataTemplate Wide { get; set; }
        public DataTemplate Link { get; set; }
        public DataTemplate Update { get; set; }

        public override DataTemplate SelectTemplate(object item, DependencyObject container)
        {
            switch (item)
            {
                case HeaderRow _: return Header;
                case LinkRow _: return Link;
                case UpdateRow _: return Update;
                case OptionRow o: return o.Kind == OptionKind.Table || o.Kind == OptionKind.Code || o.Def.Wide ? Wide : Option;
                default: return null;
            }
        }
    }
}
