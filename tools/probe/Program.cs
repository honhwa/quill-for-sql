using System; using System.Collections.Generic; using System.IO; using System.Linq; using System.Reflection;
using Microsoft.SqlServer.TransactSql.ScriptDom;
class P { static void Main(string[] a) {
  var asm = typeof(TSqlFragment).Assembly;
  Console.WriteLine("ASM " + asm.GetName().Version);
  Console.WriteLine("PARSERS " + string.Join(",", asm.GetTypes().Where(t => t.Name.StartsWith("TSql") && t.Name.EndsWith("Parser") && !t.IsAbstract).Select(t=>t.Name)));
  Console.WriteLine("SQLVERSION " + string.Join(",", Enum.GetNames(typeof(SqlVersion))));
  if (a.Length > 0 && a[0] == "tokens") Console.WriteLine(string.Join(" ", Enum.GetNames(typeof(TSqlTokenType))));
  if (a.Length > 0 && a[0] == "type") { foreach (var n in a.Skip(1)) { var t = asm.GetTypes().First(x => x.Name == n); Console.WriteLine(n + " : " + t.BaseType.Name + " { " + string.Join(", ", t.GetProperties(BindingFlags.Public|BindingFlags.Instance|BindingFlags.DeclaredOnly).Select(p => p.PropertyType.Name + " " + p.Name)) + " }"); } }
  if (a.Length > 0 && a[0] == "parse") { var p = new TSql170Parser(true); IList<ParseError> errs; var f = p.Parse(new StringReader(File.ReadAllText(a[1])), out errs); foreach (var e in errs) Console.WriteLine("ERR " + e.Line + ":" + e.Column + " " + e.Message); Dump(f, 0); }
}
static void Dump(TSqlFragment f, int d) { if (f == null) return; Console.WriteLine(new string(' ', d*2) + f.GetType().Name + " [" + f.FirstTokenIndex + ".." + f.LastTokenIndex + "] " + string.Join(" ", Enumerable.Range(f.FirstTokenIndex, Math.Max(0, Math.Min(f.LastTokenIndex - f.FirstTokenIndex + 1, 12))).Select(i => f.ScriptTokenStream[i].Text.Replace("\n","\\n").Replace("\r",""))));
  foreach (var p in f.GetType().GetProperties()) { if (p.Name == "ScriptTokenStream" || p.GetIndexParameters().Length > 0) continue; var v = p.GetValue(f); if (v is TSqlFragment c) Dump(c, d+1); else if (v is System.Collections.IEnumerable e && !(v is string)) foreach (var x in e) if (x is TSqlFragment cc) Dump(cc, d+1); } }
}
