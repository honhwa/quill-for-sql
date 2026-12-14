using Quill.Core.Crud;
using Quill.Core.Settings;

namespace Quill.Settings.Model
{
    /// <summary>The built-in text a template option uses while it is empty, to start your own from.</summary>
    public static class Templates
    {
        public static string BuiltIn(OptionDef d)
        {
            if (d.Kind != OptionKind.Code || d.Chain.Length < 2) return null;
            var owner = d.Chain[d.Chain.Length - 2].PropertyType;
            if (owner == typeof(CrudSelectSettings)) return CrudTemplates.Select;
            if (owner == typeof(CrudInsertSettings)) return CrudTemplates.Insert;
            if (owner == typeof(CrudUpdateSettings)) return CrudTemplates.Update;
            if (owner == typeof(CrudDeleteSettings)) return CrudTemplates.Delete;
            return null;
        }
    }
}
