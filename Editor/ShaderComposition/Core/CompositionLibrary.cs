using System.Collections.Generic;

namespace InfinityTech.Rendering.ShaderComposition
{
    // Reads composition sources by asset path ("Packages/<package>/...", "Assets/..."). The Editor reads through the
    // asset database's physical paths; tests read from memory.
    internal interface ICompositionSourceProvider
    {
        bool TryRead(string path, out string text);
    }

    // One source text the compilation read, kept for dependency tracking and snapshot hashing.
    internal sealed class CompositionInput
    {
        internal readonly string path;
        internal readonly string text;

        internal CompositionInput(string path, string text)
        {
            this.path = path;
            this.text = text;
        }
    }

    // The declarations visible to one shader: its own file and every library it imports, transitively. A name is
    // declared once per kind across all of them.
    internal sealed class CompositionLibrary
    {
        private readonly ICompositionSourceProvider m_Provider;
        private readonly CompositionDiagnostics m_Diagnostics;
        private readonly List<CompositionInput> m_Inputs = new List<CompositionInput>();
        private readonly HashSet<string> m_Loaded = new HashSet<string>();
        private readonly HashSet<string> m_Loading = new HashSet<string>();

        internal readonly Dictionary<string, ComponentSyntax> geometries = new Dictionary<string, ComponentSyntax>();
        internal readonly Dictionary<string, ComponentSyntax> surfaces = new Dictionary<string, ComponentSyntax>();
        internal readonly Dictionary<string, ComponentSyntax> shadings = new Dictionary<string, ComponentSyntax>();
        internal readonly Dictionary<string, FeatureSyntax> features = new Dictionary<string, FeatureSyntax>();
        internal readonly Dictionary<string, PassSyntax> passes = new Dictionary<string, PassSyntax>();
        internal readonly Dictionary<string, PassSetSyntax> passSets = new Dictionary<string, PassSetSyntax>();
        internal readonly List<ShaderSyntax> shaders = new List<ShaderSyntax>();

        internal CompositionLibrary(ICompositionSourceProvider provider, CompositionDiagnostics diagnostics)
        {
            m_Provider = provider;
            m_Diagnostics = diagnostics;
        }

        internal IReadOnlyList<CompositionInput> inputs => m_Inputs;

        // Loads a file and its imports; returns false when the file itself cannot be read.
        internal bool Load(string path, CompositionLocation importedFrom)
        {
            if (m_Loaded.Contains(path))
            {
                return true;
            }
            if (m_Loading.Contains(path))
            {
                m_Diagnostics.Error(importedFrom, "import cycle through '" + path + "'");
                return true;
            }
            if (!m_Provider.TryRead(path, out string text))
            {
                m_Diagnostics.Error(importedFrom, "cannot read '" + path + "'");
                return false;
            }
            m_Loading.Add(path);
            m_Inputs.Add(new CompositionInput(path, text));
            CompositionFileSyntax file = CompositionParser.Parse(path, text, m_Diagnostics);
            foreach (ImportSyntax import in file.imports)
            {
                Load(import.path, import.location);
            }
            foreach (DeclarationSyntax declaration in file.declarations)
            {
                Register(declaration);
            }
            m_Loading.Remove(path);
            m_Loaded.Add(path);
            return true;
        }

        private void Register(DeclarationSyntax declaration)
        {
            switch (declaration)
            {
                case ComponentSyntax component when component.kind == EComponentKind.Geometry:
                    Add(geometries, component, "geometry");
                    break;
                case ComponentSyntax component when component.kind == EComponentKind.Surface:
                    Add(surfaces, component, "surface");
                    break;
                case ComponentSyntax component:
                    Add(shadings, component, "shading");
                    break;
                case FeatureSyntax feature:
                    Add(features, feature, "feature");
                    break;
                case PassSyntax pass:
                    Add(passes, pass, "pass");
                    break;
                case PassSetSyntax passSet:
                    Add(passSets, passSet, "passset");
                    break;
                case ShaderSyntax shader:
                    shaders.Add(shader);
                    break;
            }
        }

        private void Add<T>(Dictionary<string, T> table, T declaration, string kind) where T : DeclarationSyntax
        {
            if (table.TryGetValue(declaration.name, out T existing))
            {
                m_Diagnostics.Error(declaration.location, kind + " '" + declaration.name + "' is already declared at " + existing.location);
                return;
            }
            table.Add(declaration.name, declaration);
        }
    }
}
