using System.Text.RegularExpressions;
using System.Xml.Linq;

internal static class ModernSourceIsolationTests
{
    private static readonly string[] ForbiddenSymbols =
    {
        "NET8_0",
        "NET8_0_OR_GREATER",
        "NET8_OR_GREATER",
        "NET11_0",
        "NET11_0_OR_GREATER",
        "NET11_OR_GREATER",
    };

    private static readonly Regex ForbiddenDirective = new(
        @"^\s*#(?:if|elif)\b[^\r\n]*\bNET(?:8|11)(?:_0(?:_OR_GREATER)?|_OR_GREATER)\b",
        RegexOptions.Compiled | RegexOptions.CultureInvariant | RegexOptions.Multiline);

    private static readonly string[] ModernOwnedSources =
    {
        @"LianaTrie\LianaTrie.cs",
        @"LianaTrie\LTrieRootNode.cs",
        @"Storage\StorageLayer.cs",
    };

    internal static void ValidateCurrentRepository() => Validate(ResolveRepositoryRoot(null));

    internal static void Validate(string repositoryRoot)
    {
        repositoryRoot = ValidateRepositoryRoot(repositoryRoot);
        VerifyDetectorContracts();
        VerifySourceTrees(repositoryRoot);
        VerifyModernProject(repositoryRoot, "DBreeze.Net8");
        VerifyModernProject(repositoryRoot, "DBreeze.Net11");
        VerifyDeployer(repositoryRoot);
    }

    internal static string ResolveRepositoryRoot(string explicitRoot)
    {
        var candidates = new List<string>();
        if (!String.IsNullOrWhiteSpace(explicitRoot))
            candidates.Add(explicitRoot);

        string environmentRoot = Environment.GetEnvironmentVariable("DBREEZE_REPOSITORY_ROOT");
        if (!String.IsNullOrWhiteSpace(environmentRoot))
            candidates.Add(environmentRoot);

        candidates.Add(Environment.CurrentDirectory);
        candidates.Add(AppContext.BaseDirectory);

        foreach (string candidate in candidates)
        {
            DirectoryInfo directory;
            try
            {
                directory = new DirectoryInfo(Path.GetFullPath(candidate));
            }
            catch
            {
                continue;
            }

            while (directory != null)
            {
                if (IsRepositoryRoot(directory.FullName))
                    return directory.FullName;
                directory = directory.Parent;
            }
        }

        throw new DirectoryNotFoundException(
            "DBreeze repository root was not found. Supply --repository-root or DBREEZE_REPOSITORY_ROOT.");
    }

    private static string ValidateRepositoryRoot(string repositoryRoot)
    {
        if (String.IsNullOrWhiteSpace(repositoryRoot))
            throw new ArgumentException("Repository root is required.", nameof(repositoryRoot));

        string fullPath = Path.GetFullPath(repositoryRoot);
        if (!IsRepositoryRoot(fullPath))
            throw new DirectoryNotFoundException("Not a DBreeze repository root: " + fullPath);
        return fullPath;
    }

    private static bool IsRepositoryRoot(string path) =>
        File.Exists(Path.Combine(path, "DBreeze", "DBreeze.csproj")) &&
        File.Exists(Path.Combine(path, "DBreeze.Net8", "DBreeze.Net8.csproj"));

    private static void VerifySourceTrees(string repositoryRoot)
    {
        var violations = new List<string>();
        foreach (string sourceRootName in new[] { "DBreeze", "DBreeze.Net8", "DBreeze.Net11" })
        {
            string sourceRoot = Path.Combine(repositoryRoot, sourceRootName);
            foreach (string file in Directory.EnumerateFiles(sourceRoot, "*.cs", SearchOption.AllDirectories))
            {
                if (ContainsPathSegment(file, sourceRoot, "bin") ||
                    ContainsPathSegment(file, sourceRoot, "obj"))
                {
                    continue;
                }

                string source = File.ReadAllText(file);
                Match match = ForbiddenDirective.Match(source);
                if (match.Success)
                {
                    int line = 1;
                    for (int index = 0; index < match.Index; index++)
                    {
                        if (source[index] == '\n')
                            line++;
                    }
                    violations.Add(Path.GetRelativePath(repositoryRoot, file) + ":" + line +
                        " contains " + match.Value.Trim());
                }
            }
        }

        if (violations.Count != 0)
        {
            throw new InvalidDataException(
                "Exact Net8/Net11 preprocessor directives are forbidden in DBreeze library source:\n" +
                String.Join("\n", violations));
        }
    }

    private static bool ContainsPathSegment(string file, string root, string segment) =>
        Path.GetRelativePath(root, file)
            .Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
            .Any(value => String.Equals(value, segment, StringComparison.OrdinalIgnoreCase));

    private static void VerifyModernProject(string repositoryRoot, string name)
    {
        string projectPath = Path.Combine(repositoryRoot, name, name + ".csproj");
        XDocument project = XDocument.Load(projectPath, LoadOptions.PreserveWhitespace);

        string propsPath = Path.Combine(repositoryRoot, "DBreeze.Net8", "DBreeze.Modern.props");
        if (!project.Descendants("Import").Any(node =>
            ((string)node.Attribute("Project"))?.EndsWith("DBreeze.Modern.props", StringComparison.Ordinal) == true))
            throw new InvalidDataException(name + " must import the shared source list.");
        var elements = project.Descendants().Concat(XDocument.Load(propsPath).Descendants());

        // The shipping Deployer passes DefineConstants as an MSBuild global property.
        // Without this opt-in the project cannot append its DBREEZE_* symbols.
        string localProperties = (string)project.Root.Attribute("TreatAsLocalProperty") ?? String.Empty;
        if (!localProperties.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Contains("DefineConstants", StringComparer.OrdinalIgnoreCase))
        {
            throw new InvalidDataException(
                name + " must allow project symbols to extend the deployer's /p:DefineConstants.");
        }

        string[] manualSymbols = elements
            .Where(element => element.Name.LocalName == "DefineConstants")
            .SelectMany(element => element.Value.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            .Where(IsForbiddenSymbol)
            .Distinct(StringComparer.Ordinal)
            .ToArray();
        if (manualSymbols.Length != 0)
        {
            throw new InvalidDataException(
                name + " manually defines target-framework symbols: " +
                String.Join(", ", manualSymbols));
        }

        string[] includes = elements
            .Where(element => element.Name.LocalName == "Compile")
            .Select(element => (string)element.Attribute("Include"))
            .Where(value => !String.IsNullOrWhiteSpace(value))
            .Select(NormalizeProjectPath)
            .ToArray();

        foreach (string relativeSource in ModernOwnedSources)
        {
            string localPath = Path.Combine(repositoryRoot, "DBreeze.Net8",
                relativeSource.Replace('\\', Path.DirectorySeparatorChar));
            if (!File.Exists(localPath))
                throw new FileNotFoundException("Modern-owned source is missing.", localPath);

            string forbiddenLink = NormalizeProjectPath(@"..\DBreeze\" + relativeSource);
            if (includes.Contains(forbiddenLink, StringComparer.OrdinalIgnoreCase))
                throw new InvalidDataException(name + " still links legacy source: " + forbiddenLink);
        }
    }

    private static string NormalizeProjectPath(string value) =>
        value.Replace('/', '\\').Trim();

    private static void VerifyDeployer(string repositoryRoot)
    {
        string deployerPath = Path.Combine(repositoryRoot, "Deployment", "Deployer", "Deployer", "Program.cs");
        string[] lines = File.ReadAllLines(deployerPath);
        const string prefix = "const string modernSymbols = ";
        string declaration = lines.Single(line => line.TrimStart().StartsWith(prefix, StringComparison.Ordinal));
        var symbols = ExtractStringLiterals(declaration).Single().Split(';').ToHashSet(StringComparer.Ordinal);
        if (!symbols.SetEquals(new[] { "TRACE", "RELEASE", "NETCOREAPP1_0", "NET40", "NETCOREAPP2_0",
            "NET50", "NET6FUNC", "NET6_0" }))
            throw new InvalidDataException("Review the shared Net8 and Net11 deployment symbols.");

        foreach (string version in new[] { "8", "11" })
        {
            string project = $@"DBreeze.Net{version}\DBreeze.Net{version}.csproj";
            string invocation = lines.Single(line => line.Contains("Utils.Compile(", StringComparison.Ordinal)
                && line.Contains(project, StringComparison.Ordinal));
            VerifyCompile(invocation, version);
        }
    }

    private static void VerifyCompile(string invocation, string version)
    {
        string argumentsText = invocation.Substring(invocation.IndexOf("Utils.Compile(", StringComparison.Ordinal) +
            "Utils.Compile(".Length);
        int closing = argumentsText.LastIndexOf(')');
        if (closing < 0)
            throw new InvalidDataException("The deployer compile invocation is malformed.");

        string[] arguments = SplitTopLevelArguments(argumentsText.Substring(0, closing));
        if (arguments.Length != 7 || arguments[4] != "modernSymbols" ||
            arguments[3] != $"\"net{version}.0\"" || arguments[6] != $"\"NET{version}_0\"")
            throw new InvalidDataException("Unexpected deployment arguments for Net" + version);
    }

    private static bool IsForbiddenSymbol(string symbol) =>
        ForbiddenSymbols.Contains(symbol, StringComparer.Ordinal);

    private static string[] SplitTopLevelArguments(string text)
    {
        var arguments = new List<string>();
        int start = 0;
        int depth = 0;
        bool inString = false;
        bool verbatim = false;

        for (int index = 0; index < text.Length; index++)
        {
            char character = text[index];
            if (inString)
            {
                if (!verbatim && character == '\\')
                {
                    index++;
                    continue;
                }
                if (character != '"')
                    continue;
                if (verbatim && index + 1 < text.Length && text[index + 1] == '"')
                {
                    index++;
                    continue;
                }
                inString = false;
                continue;
            }

            if (character == '"')
            {
                inString = true;
                verbatim = index > 0 && text[index - 1] == '@';
            }
            else if (character == '(')
            {
                depth++;
            }
            else if (character == ')')
            {
                depth--;
            }
            else if (character == ',' && depth == 0)
            {
                arguments.Add(text.Substring(start, index - start).Trim());
                start = index + 1;
            }
        }

        if (inString || depth != 0)
            throw new InvalidDataException("Malformed C# argument list.");
        arguments.Add(text.Substring(start).Trim());
        return arguments.ToArray();
    }

    private static IEnumerable<string> ExtractStringLiterals(string expression)
    {
        foreach (Match match in Regex.Matches(expression, "@?\"(?:\"\"|\\\\.|[^\"])*\""))
        {
            string literal = match.Value;
            bool verbatim = literal.StartsWith("@\"", StringComparison.Ordinal);
            int prefix = verbatim ? 2 : 1;
            string value = literal.Substring(prefix, literal.Length - prefix - 1);
            yield return verbatim ? value.Replace("\"\"", "\"") : Regex.Unescape(value);
        }
    }

    private static void VerifyDetectorContracts()
    {
        foreach (string directive in new[]
                 {
                     "#if NET11_0",
                     "#elif NET11_0_OR_GREATER",
                     "#if NET8_0",
                     " #elif NET8_0_OR_GREATER",
                     "#if NET8_OR_GREATER && RELEASE",
                 })
        {
            if (!ForbiddenDirective.IsMatch(directive))
                throw new InvalidOperationException("Isolation detector missed: " + directive);
        }

        foreach (string allowed in new[] { "#if NET8_HOST", "// #if NET8_0", "#if NET6_0" })
        {
            if (ForbiddenDirective.IsMatch(allowed))
                throw new InvalidOperationException("Isolation detector rejected: " + allowed);
        }
    }
}
