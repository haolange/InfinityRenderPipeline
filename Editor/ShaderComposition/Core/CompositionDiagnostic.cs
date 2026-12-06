using System.Collections.Generic;

namespace InfinityTech.Rendering.ShaderComposition
{
    internal enum ECompositionSeverity
    {
        Error = 0,
        Warning = 1
    }

    // A position in a composition source: asset path, 1-based line and column.
    internal readonly struct CompositionLocation
    {
        internal readonly string path;
        internal readonly int line;
        internal readonly int column;

        internal CompositionLocation(string path, int line, int column)
        {
            this.path = path;
            this.line = line;
            this.column = column;
        }

        public override string ToString()
        {
            return path + "(" + line + "," + column + ")";
        }
    }

    // One finding of the composition compiler, located in its source.
    internal sealed class CompositionDiagnostic
    {
        internal readonly ECompositionSeverity severity;
        internal readonly CompositionLocation location;
        internal readonly string message;

        internal CompositionDiagnostic(ECompositionSeverity severity, CompositionLocation location, string message)
        {
            this.severity = severity;
            this.location = location;
            this.message = message;
        }

        public override string ToString()
        {
            string kind = severity == ECompositionSeverity.Error ? "error" : "warning";
            return location + ": " + kind + ": " + message;
        }
    }

    // The findings of one compilation, in the order they were raised.
    internal sealed class CompositionDiagnostics
    {
        private readonly List<CompositionDiagnostic> m_Items = new List<CompositionDiagnostic>();

        internal IReadOnlyList<CompositionDiagnostic> items => m_Items;

        internal bool hasErrors
        {
            get;
            private set;
        }

        internal void Error(CompositionLocation location, string message)
        {
            m_Items.Add(new CompositionDiagnostic(ECompositionSeverity.Error, location, message));
            hasErrors = true;
        }

        internal void Warning(CompositionLocation location, string message)
        {
            m_Items.Add(new CompositionDiagnostic(ECompositionSeverity.Warning, location, message));
        }
    }
}
