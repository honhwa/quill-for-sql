using System;
using System.Collections.Generic;

namespace Quill.Core.Completion
{
    public enum SignatureKind
    {
        BuiltinFunction,
        /// <summary>Scalar or table-valued user function.</summary>
        Function,
        Procedure,
        /// <summary>A documented system procedure such as sp_executesql (not in the loaded metadata).</summary>
        SystemProcedure,
    }

    /// <summary>One parameter of a signature, with its place in <see cref="SignatureInfo.Label"/>.</summary>
    public sealed class SignatureParameter
    {
        public string Name { get; set; } = "";
        /// <summary>Declared type for procedures and user functions; null for most built-ins.</summary>
        public string DataType { get; set; }
        /// <summary>May be left out (a default value, or a built-in's optional argument).</summary>
        public bool IsOptional { get; set; }
        public bool IsOutput { get; set; }
        /// <summary>Repeats (CONCAT, COALESCE): every later argument maps to it too.</summary>
        public bool IsVariadic { get; set; }
        /// <summary>Short help for the parameter, or null.</summary>
        public string Documentation { get; set; }
        /// <summary>The text that stands for the parameter inside the signature label.</summary>
        public string Label { get; set; } = "";
        /// <summary>Offset of <see cref="Label"/> within <see cref="SignatureInfo.Label"/>.</summary>
        public int LabelStart { get; set; }
        public override string ToString() => Label;
    }

    /// <summary>A procedure or function signature as shown by parameter info.</summary>
    public sealed class SignatureInfo
    {
        /// <summary>"DATEADD", "dbo.uspGetCustomer".</summary>
        public string Name { get; set; } = "";
        /// <summary>The full text: "DATEADD(datepart, number, date) returns datetime".</summary>
        public string Label { get; set; } = "";
        public string Documentation { get; set; }
        public string ReturnType { get; set; }
        public SignatureKind Kind { get; set; }
        public IReadOnlyList<SignatureParameter> Parameters { get; set; } = Array.Empty<SignatureParameter>();
        public override string ToString() => Label;
    }

    /// <summary>The call around the caret and the argument the caret is in.</summary>
    public sealed class SignatureHelpResult
    {
        public SignatureInfo Signature { get; set; }
        /// <summary>Index into <see cref="SignatureInfo.Parameters"/> of the argument at the caret, or -1 (none, or too many arguments).</summary>
        public int ActiveParameter { get; set; } = -1;
        /// <summary>Zero-based position of the argument at the caret (commas before it).</summary>
        public int ArgumentIndex { get; set; }
        /// <summary>The argument is written as "@name = value" (EXEC).</summary>
        public string NamedArgument { get; set; }
        /// <summary>Start of the call: the function or procedure name.</summary>
        public int ApplicableStart { get; set; }
        /// <summary>From the name to the closing parenthesis (or to the caret / statement end when there is none yet).</summary>
        public int ApplicableLength { get; set; }
        /// <summary>Offset of the call's "(", or -1 for EXEC.</summary>
        public int OpenParen { get; set; } = -1;
        public SignatureParameter Active => Signature != null && ActiveParameter >= 0 && ActiveParameter < Signature.Parameters.Count ? Signature.Parameters[ActiveParameter] : null;
        public override string ToString() => $"{Signature?.Label} [{ActiveParameter}]";
    }
}
