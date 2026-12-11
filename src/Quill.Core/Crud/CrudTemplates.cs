using Quill.Core.Settings;

namespace Quill.Core.Crud
{
    /// <summary>
    /// Quill's built-in CRUD templates, modelled on SQL Complete's: drop the procedure if it exists, then create it
    /// with NOCOUNT and XACT_ABORT on and the statement inside a transaction. When a "return row" option is off,
    /// the select after the insert/update is commented out rather than left out (as SQL Complete does), so it can
    /// be switched on by hand. The output is formatted with the active profile afterwards, so layout here does
    /// not matter.
    /// </summary>
    public static class CrudTemplates
    {
        private const string Header =
@"if object_id(N'$procedureSchema; format=""string""$.$procedure; format=""string""$', N'P') is not null
    drop procedure $procedureSchema; format=""id""$.$procedure; format=""id""$;
go

create procedure $procedureSchema; format=""id""$.$procedure; format=""id""$
    $parameters$
as
set nocount on;
set xact_abort on;

begin tran;

";

        public const string Select = Header +
@"select $columns$
from $schema; format=""id""$.$table; format=""id""$
$if(where)$
where $where$
$endif$
;

commit;
go
";

        public const string Insert = Header +
@"$if(insertColumns)$
insert into $schema; format=""id""$.$table; format=""id""$ ($insertColumns$)
values ($values$);
$else$
insert into $schema; format=""id""$.$table; format=""id""$ default values;
$endif$
$if(where)$

$if(!select)$/*$endif$
select $columns$
from $schema; format=""id""$.$table; format=""id""$
where $where$;
$if(!select)$*/$endif$
$endif$

commit;
go
";

        public const string Update = Header +
@"update $schema; format=""id""$.$table; format=""id""$
set $assignments$
where $where$;

$if(!select)$/*$endif$
select $columns$
from $schema; format=""id""$.$table; format=""id""$
where $where$;
$if(!select)$*/$endif$

commit;
go
";

        public const string Delete = Header +
@"delete from $schema; format=""id""$.$table; format=""id""$
where $where$;

commit;
go
";

        /// <summary>The template a procedure page uses: its own when set, otherwise the built-in one.</summary>
        public static string For(CrudOperation operation, CrudProcedureSettings settings)
        {
            if (!string.IsNullOrWhiteSpace(settings?.Template)) return settings.Template;
            switch (operation)
            {
                case CrudOperation.Select: return Select;
                case CrudOperation.Insert: return Insert;
                case CrudOperation.Update: return Update;
                default: return Delete;
            }
        }
    }
}
