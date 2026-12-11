namespace Quill.Core.Settings
{
    public enum CrudColumnOrder
    {
        /// <summary>Table order (column_id).</summary>
        OrdinalNumber,
        Alphabetical,
    }

    /// <summary>
    /// Generate CRUD Procedures (SQL Complete's CRUD option pages): which procedures to script, their names and
    /// templates. Defaults are SQL Complete's.
    /// </summary>
    public sealed class CrudSettings
    {
        /// <summary>Order of the columns in every list (select list, parameters, assignments).</summary>
        public CrudColumnOrder ColumnOrder { get; set; } = CrudColumnOrder.OrdinalNumber;

        public CrudSelectSettings Select { get; set; } = new CrudSelectSettings();
        public CrudInsertSettings Insert { get; set; } = new CrudInsertSettings();
        public CrudUpdateSettings Update { get; set; } = new CrudUpdateSettings();
        public CrudDeleteSettings Delete { get; set; } = new CrudDeleteSettings();
    }

    /// <summary>One procedure page: on/off, name template and script template.</summary>
    public abstract class CrudProcedureSettings
    {
        protected CrudProcedureSettings(string defaultName)
        {
            Name = defaultName;
        }

        public bool Enabled { get; set; } = true;

        /// <summary>
        /// Procedure name; <c>$table$</c> and <c>$schema$</c> are replaced. A schema prefix puts the procedure in
        /// another schema (<c>api.$table$Select</c>); without one it goes into the table's schema.
        /// </summary>
        public string Name { get; set; }

        /// <summary>
        /// Script template for this procedure; empty uses Quill's built-in template (see Quill.Core.Crud.CrudTemplates).
        /// Placeholders: <c>$schema$ $table$ $procedureSchema$ $procedure$ $parameters$ $columns$ $where$</c>, plus
        /// <c>$insertColumns$ $values$</c> (insert) and <c>$assignments$</c> (update). Add <c>; format="id"</c> to
        /// bracket a name when it needs it, <c>; format="string"</c> inside N'...' literals. Conditionals:
        /// <c>$if(select)$ ... $else$ ... $endif$</c>, <c>$if(!select)$</c>; a string placeholder is true when not empty.
        /// </summary>
        public string Template { get; set; } = "";
    }

    public sealed class CrudSelectSettings : CrudProcedureSettings
    {
        public CrudSelectSettings() : base("usp_$table$_Select") { }

        /// <summary>
        /// "Return all data if input parameters are null": each key condition becomes
        /// <c>(Id = @Id or @Id is null)</c> and the parameters default to null.
        /// </summary>
        public bool ReturnAllIfParametersNull { get; set; } = true;
    }

    public sealed class CrudInsertSettings : CrudProcedureSettings
    {
        public CrudInsertSettings() : base("usp_$table$_Insert") { }

        /// <summary>"Return inserted row": select the new row (by its identity or key) after the insert.</summary>
        public bool ReturnInsertedRow { get; set; } = true;
    }

    public sealed class CrudUpdateSettings : CrudProcedureSettings
    {
        public CrudUpdateSettings() : base("usp_$table$_Update") { }

        /// <summary>"Return updated row": select the row after the update.</summary>
        public bool ReturnUpdatedRow { get; set; } = true;
    }

    public sealed class CrudDeleteSettings : CrudProcedureSettings
    {
        public CrudDeleteSettings() : base("usp_$table$_Delete") { }
    }
}
