// -----------------------------------------------------------------------------
// Command-line documentation generator for ASP.NET Core solutions.
// - Scans controllers (and related layers)
// - Asks Azure OpenAI to draft README/XML docs per controller
// - Produces Architecture.md and two PlantUML diagrams (component & class)
// - Writes ALL artifacts to <repoRoot>\docs-output\
//
// Required env vars:
//   AZURE_OPENAI_ENDPOINT, AZURE_OPENAI_KEY, AZURE_OPENAI_DEPLOYMENT
// Usage:
//   dotnet run -- <optional-target-folder>
// -----------------------------------------------------------------------------

using Azure.AI.OpenAI;
using OpenAI.Chat;
using System.ClientModel;
using System.Text;
using System.Text.RegularExpressions;

internal class Program
{
    private const string DefaultTargetProjectName = "WebUI_Client";
    private const string OutputFolderName = "docs-output";   // <— single place for all artifacts
    private const string OutputReadmeFile = "README.md";

    public static async Task<int> Main(string[] args)
    {
        try
        {
            // --- Azure config (env) ---
            string endpoint = Environment.GetEnvironmentVariable("AZURE_OPENAI_ENDPOINT") ?? "";
            string apiKey = Environment.GetEnvironmentVariable("AZURE_OPENAI_KEY") ?? "";
            string deploymentName = Environment.GetEnvironmentVariable("AZURE_OPENAI_DEPLOYMENT") ?? "";
            if (string.IsNullOrWhiteSpace(endpoint) || string.IsNullOrWhiteSpace(apiKey) || string.IsNullOrWhiteSpace(deploymentName))
            {
                Console.WriteLine("ERROR: AZURE_OPENAI_ENDPOINT / AZURE_OPENAI_KEY / AZURE_OPENAI_DEPLOYMENT not set.");
                return 1;
            }

            // --- Find repo root & target folder ---
            string current = Directory.GetCurrentDirectory();
            string repoRoot = FindRepoRoot(current);

            string? argPath = args.Length > 0 ? args[0] : null;
            string targetFolder;
            if (!string.IsNullOrWhiteSpace(argPath) && Directory.Exists(argPath))
            {
                string supplied = Path.GetFullPath(argPath);
                targetFolder = supplied;
                Console.WriteLine($"Using explicit path from args: {targetFolder}");
            }
            else
            {
                // Prefer <repoRoot>/<DefaultTargetProjectName>, otherwise fallback to repo root
                string preferred = Path.Combine(repoRoot, DefaultTargetProjectName);
                if (Directory.Exists(preferred))
                {
                    targetFolder = preferred;
                    Console.WriteLine($"Target folder resolved to: {targetFolder}");
                }
                else
                {
                    Console.WriteLine($"'{DefaultTargetProjectName}' not under repo. Using repo root.");
                    targetFolder = repoRoot;
                }
            }

            return await RunGenerationAsync(repoRoot, targetFolder, endpoint, apiKey, deploymentName);
        }
        catch (Exception ex)
        {
            Console.WriteLine("Unhandled exception: " + ex);
            return 1;
        }
    }


    /// <summary>
    /// Scans the target folder for controllers/services/middleware/models, calls Azure OpenAI to create controller-level
    /// README + XML doc comments, and writes a combined README. Also triggers architecture generation (Architecture.md and .puml files).
    /// </summary>
    /// <param name="repoRoot">Absolute path to the repository root (contains .git or a .sln).</param>
    /// <param name="targetFolder">Folder under which controller files are scanned (usually the Web UI project).</param>
    /// <param name="endpoint">Azure OpenAI endpoint (from env).</param>
    /// <param name="apiKey">Azure OpenAI API key (from env).</param>
    /// <param name="deploymentName">Azure OpenAI Chat deployment name.</param>
    private static async Task<int> RunGenerationAsync(
        string repoRoot,
        string targetFolder,
        string endpoint,
        string apiKey,
        string deploymentName)
    {
        Console.WriteLine($"Scanning controllers under: {targetFolder}");

        // Primary targets
        var controllerFiles = SafeGetFiles(targetFolder, "*Controller.cs");
        if (controllerFiles.Count == 0)
        {
            Console.WriteLine("❌ No controller files found.");
            PrintDirectoryTree(targetFolder, depth: 1);
            return 1;
        }
        Console.WriteLine($"Found {controllerFiles.Count} controller file(s).");

        // Scan other layers so AI + fallback diagrams include them
        var serviceFiles = SafeGetFiles(targetFolder, "*Service*.cs");
        var middlewareFiles = SafeGetFiles(targetFolder, "*Middleware*.cs")
                                .Concat(SafeGetFiles(targetFolder, "Middleware\\*.cs"))
                                .Distinct().ToList();
        var modelFiles = SafeGetFiles(targetFolder, "*Model*.cs")
                                .Concat(SafeGetFiles(targetFolder, "Models\\*.cs"))
                                .Concat(SafeGetFiles(targetFolder, "Entities\\*.cs"))
                                .Distinct().ToList();

        // Program/Startup anywhere under repo (to detect auth)
        var programFiles = SafeGetFiles(repoRoot, "Program.cs")
                                .Concat(SafeGetFiles(repoRoot, "Startup.cs"))
                                .Distinct().ToList();

        bool hasAuth = DetectAuthentication(middlewareFiles, programFiles);

        // --- Azure OpenAI client ---
        var credential = new ApiKeyCredential(apiKey);
        var azureClient = new AzureOpenAIClient(new Uri(endpoint), credential);
        var chatClient = azureClient.GetChatClient(deploymentName);

        var outputs = new List<string>();
        var controllerSummaries = new List<string>();

        // For “rich” class-diagram fallback (types + params)
        var controllerMethodMap = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        var modelFieldMap = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);

        foreach (var file in controllerFiles)
        {
            Console.WriteLine($"\n--- Generating docs for: {Path.GetFileName(file)} ---");
            var code = await File.ReadAllTextAsync(file);

            var system = new SystemChatMessage(
                "You are a senior .NET developer and documentation engineer. Produce high-quality, consistent documentation and XML doc-comments suitable for a professional codebase."
            );

            var userPrompt = @$"INPUT: A C# ASP.NET Core controller file. TASK: Produce TWO outputs in this exact order:
                                1) Markdown README summary (start with '---README---' on its own line):
                                   - H1 title (# ControllerName)
                                   - 1–2 sentence purpose
                                   - Table of endpoints (HTTP VERB, Route, Method, short description)
                                   - Example curl for one endpoint
                                   - Auth notes if inferred from attributes
                                2) XML doc comments (start with '---XML---' on its own line):
                                   - For each public action:
                                       /// <summary>...</summary>
                                       /// <param name=""..."" />
                                       /// <returns>...</returns>
                                   - Keep concise and ready to paste.
                                RULES:
                                - Output text only. Use '---README---' and '---XML---' exactly.
                                - If route is absent, infer from action/controller names.
                                - Short, professional language.
                                ---BEGIN CODE---
                                {code}
                                ---END CODE---";

            var messages = new ChatMessage[] { system, new UserChatMessage(userPrompt) };
            var options = new ChatCompletionOptions { MaxOutputTokenCount = 2000, Temperature = 0.2f };

            // IMPORTANT: use result.Value to access ChatCompletion consistently with the new SDK
            var result = await chatClient.CompleteChatAsync(messages, options);
            var completion = result.Value;

            string resultText = (completion?.Content != null && completion.Content.Count > 0)
                ? string.Join("\n\n", completion.Content.Select(c => c.Text))
                : "(no content returned)";

            Console.WriteLine("=== Preview (first 2000 chars) ===");
            Console.WriteLine(resultText.Length > 2000 ? resultText[..2000] + "..." : resultText);

            outputs.Add($"## Docs for {Path.GetFileName(file)}\n\n{resultText}");
            controllerSummaries.Add($"## {Path.GetFileName(file)}\n\n{(resultText.Length > 1200 ? resultText[..1200] + "..." : resultText)}");

            var ctrlName = Path.GetFileNameWithoutExtension(file);
            controllerMethodMap[ctrlName] = ExtractPublicMethodSignatures(code);          // with return types + parameters
        }

        // Collect fields (with types) from model files for the class diagram fallback
        foreach (var mf in modelFiles)
        {
            var name = Path.GetFileNameWithoutExtension(mf);
            var text = SafeReadAllText(mf);
            modelFieldMap[name] = ExtractPublicAutoPropsWithTypes(text);                  // with types
        }

        // Ensure docs-output folder exists at repo root
        var outDir = Path.Combine(repoRoot, OutputFolderName);
        Directory.CreateDirectory(outDir);

        // --- Architecture & PlantUMLs (AI + dynamic fallback) ---
        try
        {
            Console.WriteLine("\n=== Generating Architecture docs & diagrams ===");

            // Provide richer context to the model (capped)
            var keyFiles = controllerFiles
                .Concat(middlewareFiles)
                .Concat(serviceFiles)
                .Concat(programFiles)
                .Distinct()
                .Take(30)
                .ToList();

            var snippetBuilder = new StringBuilder();
            foreach (var f in keyFiles)
            {
                var t = SafeReadAllText(f);
                var snippet = t.Length > 800 ? t[..800] + "..." : t;
                snippetBuilder.AppendLine($"### {Path.GetFileName(f)}\n```\n{snippet}\n```");
            }

            await GenerateArchitectureAsync(
                outDir,                                // write all artifacts to docs-output
                controllerSummaries,
                azureClient,
                deploymentName,
                controllerFiles,
                modelFiles,
                serviceFiles,
                middlewareFiles,
                programFiles,
                controllerMethodMap,
                modelFieldMap,
                hasAuth,
                snippetBuilder.ToString()
            );
        }
        catch (Exception ex)
        {
            Console.WriteLine("Warning: Architecture generation failed: " + ex.Message);
        }

        // --- README.md (controllers) in docs-output ---
        string readmePath = Path.Combine(outDir, OutputReadmeFile);
        var sb = new StringBuilder();
        sb.AppendLine("# Project Documentation (Auto-generated)");
        sb.AppendLine();
        sb.AppendLine($"_Generated: {DateTime.UtcNow:O}_");
        sb.AppendLine();
        sb.AppendLine("## Overview");
        sb.AppendLine("This file contains auto-generated documentation for controllers. See `Architecture.md`, `Architecture_detailed.puml`, and `Architecture_class.puml` for the overall system view.");
        sb.AppendLine();
        sb.AppendLine("---");
        sb.AppendLine(string.Join("\n\n---\n\n", outputs));
        await File.WriteAllTextAsync(readmePath, sb.ToString());
        Console.WriteLine($"\nSaved combined README to: {readmePath}");

        return 0;
    }

    // ---------- Architecture & diagrams ----------

    /// <summary>
    /// Creates Architecture.md and two PlantUML diagrams by:
    /// 1) Prompting the LLM with summarized controllers and key code snippets.
    /// 2) Extracting the PlantUML blocks from the response.
    /// 3) Validating/wrapping the UML and building dynamic fallbacks if the AI output looks thin.
    /// 4) Writing Architecture.md and *.puml files to disk.
    /// </summary>
    private static async Task GenerateArchitectureAsync(
        string outDir,
        List<string> controllerSummaries,
        AzureOpenAIClient azureClient,
        string deploymentName,
        List<string> controllerFiles,
        List<string> modelFiles,
        List<string> serviceFiles,
        List<string> middlewareFiles,
        List<string> programFiles,
        Dictionary<string, List<string>> controllerMethodMap,
        Dictionary<string, List<string>> modelFieldMap,
        bool hasAuthDetected,
        string keySnippets)
    {
        controllerSummaries ??= new();
        var chatClient = azureClient.GetChatClient(deploymentName);

        // Keep prompt within token limits
        var shortControllers = string.Join("\n\n",
            controllerSummaries.Select(s => s.Length > 900 ? s[..900] + "..." : s).Take(10));

        var system = new SystemChatMessage(
            "You are a senior .NET solutions architect. Return an Architecture.md and two separate PlantUML blocks."
        );

        var userPrompt = @$"INPUT:
                            - Brief controller summaries:
                            {shortControllers}
                            - Key code snippets (controllers, middleware, services, program/startup):
                            {keySnippets}

                            TASK:
                            1) Produce **Architecture.md** content with headings:
                               # Title
                               ## Problem statement
                               ## What we built
                               ## Components
                               ## Data flow
                               ## Deployments & infra
                               ## Quick start
                               ## Risks & next steps
                               ## Estimated impact / time saved

                            2) Then produce **two PlantUML blocks**, each fully self-contained (@startuml/@enduml):
                               ---PLANTUML_COMPONENT_START---
                               (component-only PlantUML; MUST include an actor User, a Browser UI, controllers, services, data models;
                                and **always include Authentication/Security middleware if present**. Use packages: Client, Application,
                                Infrastructure, Data. Use 'left to right direction'.)
                               ---PLANTUML_COMPONENT_END---
                               ---PLANTUML_CLASS_START---
                               (class-only PlantUML; show controllers with public actions and signatures, and one/two key models with fields;
                                do NOT use component keywords in this block. Prefer method signatures like 'Task<IActionResult> Index()'.)
                               ---PLANTUML_CLASS_END---

                            Rules:
                            - Do not output anything outside the markdown + two marked blocks.
                            - Keep diagrams professional and compact; add a brief title.";

        var messages = new ChatMessage[] { system, new UserChatMessage(userPrompt) };
        var options = new ChatCompletionOptions { MaxOutputTokenCount = 2000, Temperature = 0.0f };

        string resultText;
        try
        {
            var result = await chatClient.CompleteChatAsync(messages, options);
            var completion = result.Value;
            resultText = (completion?.Content != null && completion.Content.Count > 0)
                ? string.Join("\n\n", completion.Content.Select(c => c.Text))
                : "";
        }
        catch
        {
            resultText = "";
        }

        // Parse by markers
        string archMd = resultText;
        string? compPuml = null;
        string? classPuml = null;

        ExtractByMarkers(ref archMd,
            "---PLANTUML_COMPONENT_START---", "---PLANTUML_COMPONENT_END---", out compPuml);
        ExtractByMarkers(ref archMd,
            "---PLANTUML_CLASS_START---", "---PLANTUML_CLASS_END---", out classPuml);

        // Ensure valid & polished PlantUML, or build dynamic fallbacks
        compPuml = EnsureWrappedPlantUml(compPuml, "component");
        classPuml = EnsureWrappedPlantUml(classPuml, "class");

        if (CompLooksThin(compPuml) || (!IncludesAuth(compPuml) && hasAuthDetected))
        {
            compPuml = BuildDynamicComponentPuml(controllerFiles, modelFiles, serviceFiles, hasAuthDetected);
        }
        if (ClassLooksThin(classPuml))
        {
            classPuml = BuildDynamicClassPumlRich(controllerFiles, controllerMethodMap, modelFieldMap);
        }

        // Save to disk (ALL into docs-output)
        try
        {
            var archPath = Path.Combine(outDir, "Architecture.md");
            if (string.IsNullOrWhiteSpace(archMd))
            {
                archMd = "# Architecture\n\n_This architecture summary was generated automatically._";
            }
            await File.WriteAllTextAsync(archPath, archMd);
            Console.WriteLine($"Saved Architecture.md to: {archPath}");

            var compPath = Path.Combine(outDir, "Architecture_detailed.puml");
            await File.WriteAllTextAsync(compPath, compPuml ?? string.Empty);
            Console.WriteLine($"Saved component PlantUML to: {compPath}");

            var classPath = Path.Combine(outDir, "Architecture_class.puml");
            await File.WriteAllTextAsync(classPath, classPuml ?? string.Empty);
            Console.WriteLine($"Saved class PlantUML to: {classPath}");
        }
        catch (Exception ex)
        {
            Console.WriteLine("Failed to save architecture files: " + ex.Message);
        }
    }

    // ---------- Fallback builders (dynamic) ----------

    /// <summary>
    /// Builds a conservative component diagram when LLM output is missing/thin.
    /// Shows User, Browser UI, Controllers, Services, Models, optional Authentication, and Database.
    /// </summary>
    private static string BuildDynamicComponentPuml(
        IEnumerable<string> controllerFiles,
        IEnumerable<string> modelFiles,
        IEnumerable<string> serviceFiles,
        bool includeAuth)
    {
        var controllers = controllerFiles.Select(Path.GetFileNameWithoutExtension).ToList();
        var models = modelFiles.Select(Path.GetFileNameWithoutExtension).ToList();
        var services = serviceFiles.Select(Path.GetFileNameWithoutExtension).ToList();

        var sb = new StringBuilder();
        sb.AppendLine("@startuml");
        sb.AppendLine("skinparam defaultFontName Arial");
        sb.AppendLine("skinparam shadowing false");
        sb.AppendLine("skinparam componentStyle rectangle");
        sb.AppendLine("left to right direction");
        sb.AppendLine("title Component View (auto-generated)");
        sb.AppendLine("actor User");
        sb.AppendLine("package \"Client\" { component \"Browser UI\" as Browser }");
        sb.AppendLine("package \"Application\" {");
        foreach (var c in controllers) sb.AppendLine($"  component {San(c)}");
        foreach (var s in services) sb.AppendLine($"  component \"{San(s)} Service\" as {SanId(s)}");
        foreach (var m in models) sb.AppendLine($"  component \"{San(m)} Model\" as {SanId(m)}");
        sb.AppendLine("}");
        if (includeAuth)
            sb.AppendLine("package \"Infrastructure\" { component Authentication }");
        else
            sb.AppendLine("package \"Infrastructure\" { }");
        sb.AppendLine("package \"Data\" { database Database }");

        foreach (var c in controllers)
        {
            var cid = SanId(c);
            sb.AppendLine($"User --> Browser : interacts");
            sb.AppendLine($"Browser --> {cid} : HTTP requests");
            if (includeAuth) sb.AppendLine($"{cid} --> Authentication : validates user");
            foreach (var s in services) sb.AppendLine($"{cid} --> {SanId(s)} : calls service API");
            foreach (var m in models) sb.AppendLine($"{cid} --> {SanId(m)} : uses model");
        }
        foreach (var s in services) sb.AppendLine($"{SanId(s)} --> Database : CRUD");

        sb.AppendLine("legend right");
        sb.AppendLine("Packages show layers. Solid arrows = runtime flow.");
        sb.AppendLine("endlegend");
        sb.AppendLine("@enduml");
        return sb.ToString();
    }

    // Rich class diagram fallback (methods with signatures + model fields with types)
    private static string BuildDynamicClassPumlRich(
        IEnumerable<string> controllerFiles,
        Dictionary<string, List<string>> controllerMethodMap,
        Dictionary<string, List<string>> modelFieldMap)
    {
        var controllers = controllerFiles.Select(Path.GetFileNameWithoutExtension).ToList();

        var sb = new StringBuilder();
        sb.AppendLine("@startuml");
        sb.AppendLine("skinparam defaultFontName Arial");
        sb.AppendLine("skinparam shadowing false");
        sb.AppendLine("skinparam classAttributeIconSize 0");
        sb.AppendLine("title Class View (auto-generated)");
        sb.AppendLine("package WebUI_Client {");

        foreach (var c in controllers)
        {
            sb.AppendLine($"  class {San(c)} <<Controller>> {{");
            if (controllerMethodMap.TryGetValue(c, out var methods))
            {
                foreach (var m in methods.Distinct())
                {
                    // Already formatted like: Task<IActionResult> Index(int id)
                    sb.AppendLine($"    + {m}");
                }
            }
            sb.AppendLine("  }");
        }

        foreach (var kv in modelFieldMap)
        {
            sb.AppendLine($"  class {San(kv.Key)} {{");
            foreach (var f in kv.Value.Distinct())
            {
                // Already formatted like: int Id
                sb.AppendLine($"    - {f}");
            }
            sb.AppendLine("  }");
        }

        sb.AppendLine("}");

        // Simple usage edges: each controller uses each model (heuristic)
        foreach (var c in controllers)
        {
            foreach (var m in modelFieldMap.Keys)
            {
                sb.AppendLine($"{San(c)} --> {San(m)} : uses");
            }
        }

        sb.AppendLine("@enduml");
        return sb.ToString();
    }

    // ---------- Helpers ----------

    // Detect Authentication
    private static bool DetectAuthentication(IEnumerable<string> middlewareFiles, IEnumerable<string> programFiles)
    {
        foreach (var f in middlewareFiles.Concat(programFiles))
        {
            var t = SafeReadAllText(f);
            if (Regex.IsMatch(t, @"UseAuthentication|AddAuthentication|\[Authorize\b", RegexOptions.IgnoreCase))
                return true;
        }
        return false;
    }

    /// <summary>
    /// Gets files recursively under <paramref name="root"/> matching the <paramref name="pattern"/>.
    /// Swallows IO exceptions and returns an empty list on error.
    /// </summary>
    private static List<string> SafeGetFiles(string root, string pattern)
    {
        try { return Directory.GetFiles(root, pattern, SearchOption.AllDirectories).ToList(); }
        catch { return new List<string>(); }
    }

    /// <summary>
    /// Reads all text from a file path, returning empty string on exceptions.
    /// </summary>
    private static string SafeReadAllText(string path)
    {
        try { return File.ReadAllText(path); } catch { return ""; }
    }

    // Extract method signatures with return types + parameters for the class diagram
    // e.g., "public Task<IActionResult> Index(int id)"  ->  "Task<IActionResult> Index(int id)"
    private static List<string> ExtractPublicMethodSignatures(string code)
    {
        var list = new List<string>();
        // Very rough regex: public [modifiers] <retType> <name>(<params>)
        var rx = new Regex(@"public\s+(?:async\s+)?([\w<>\[\]?]+(?:<[\w<>\[\],\s?]+>)?)\s+(\w+)\s*\(([^)]*)\)", RegexOptions.Multiline);
        foreach (Match m in rx.Matches(code))
        {
            string ret = m.Groups[1].Value.Trim();
            string name = m.Groups[2].Value.Trim();
            string parms = m.Groups[3].Value.Trim();
            // sanitize spaces
            parms = Regex.Replace(parms, @"\s+", " ");
            list.Add($"{ret} {name}({parms})");
        }
        return list;
    }

    // Extract public auto-properties WITH TYPES for models
    // e.g., "public int Id { get; set; }" -> "int Id"
    private static List<string> ExtractPublicAutoPropsWithTypes(string code)
    {
        var list = new List<string>();
        var rx = new Regex(@"public\s+([\w<>\[\]?]+)\s+(\w+)\s*{\s*get;\s*set;\s*}", RegexOptions.Multiline);
        foreach (Match m in rx.Matches(code))
        {
            string type = m.Groups[1].Value.Trim();
            string name = m.Groups[2].Value.Trim();
            list.Add($"{type} {name}");
        }
        return list;
    }

    /// <summary>
    /// Finds and removes a text range delimited by <paramref name="start"/> and <paramref name="end"/> markers from <paramref name="full"/>.
    /// Outputs the inner text between markers into <paramref name="inner"/>. If <paramref name="end"/> is missing,
    /// extracts until the end of the string.
    /// </summary>
    private static void ExtractByMarkers(ref string full, string start, string end, out string? inner)
    {
        inner = null;
        if (string.IsNullOrWhiteSpace(full)) return;
        int iStart = full.IndexOf(start, StringComparison.OrdinalIgnoreCase);
        if (iStart < 0) return;
        int iEnd = full.IndexOf(end, iStart + start.Length, StringComparison.OrdinalIgnoreCase);
        if (iEnd >= 0)
        {
            inner = full.Substring(iStart + start.Length, iEnd - (iStart + start.Length)).Trim();
            full = full.Remove(iStart, iEnd + end.Length - iStart).Trim();
        }
        else
        {
            inner = full[(iStart + start.Length)..].Trim();
            full = full[..iStart].Trim();
        }
    }

    /// <summary>
    /// Ensures a PlantUML snippet is wrapped with @startuml/@enduml and minimal skinparams, normalizes quotes,
    /// and, for component diagrams, converts any errant <c>class</c> syntax into component nodes.
    /// </summary>
    private static string EnsureWrappedPlantUml(string? puml, string kind)
    {
        if (string.IsNullOrWhiteSpace(puml)) return "";
        puml = puml.Trim();

        // Strip code fences if present
        if (puml.StartsWith("```"))
        {
            var lines = puml.Split('\n').Select(l => l.TrimEnd()).ToList();
            if (lines.Count > 0 && lines[0].StartsWith("```")) lines.RemoveAt(0);
            int last = lines.Count - 1;
            if (last >= 0 && lines[last].StartsWith("```")) lines.RemoveAt(last);
            puml = string.Join("\n", lines);
        }

        // In a *component* diagram, PlantUML cannot accept 'class' syntax. Convert if needed.
        if (kind.Equals("component", StringComparison.OrdinalIgnoreCase))
        {
            puml = SanitizeComponentUml(puml);
        }

        // Inject minimal skinparams & start/end if missing
        if (!puml.Contains("@startuml", StringComparison.OrdinalIgnoreCase))
        {
            var sb = new StringBuilder();
            sb.AppendLine("@startuml");
            sb.AppendLine("skinparam defaultFontName Arial");
            sb.AppendLine("skinparam shadowing false");
            if (kind == "component")
            {
                sb.AppendLine("skinparam componentStyle rectangle");
                sb.AppendLine("left to right direction");
            }
            else if (kind == "class")
            {
                sb.AppendLine("skinparam classAttributeIconSize 0");
            }
            sb.AppendLine(puml);
            sb.AppendLine("@enduml");
            puml = sb.ToString();
        }

        return puml.Replace("“", "\"").Replace("”", "\"").Replace("’", "'").Replace("`", "'");
    }

    // Convert any 'class X { ... }' lines in a component diagram into component nodes
    private static string SanitizeComponentUml(string puml)
    {
        var lines = puml.Replace("\r\n", "\n").Split('\n');
        var outLines = new List<string>(lines.Length);
        bool skippingClassBlock = false;

        foreach (var raw in lines)
        {
            var line = raw;
            if (skippingClassBlock)
            {
                if (line.Contains("}")) skippingClassBlock = false;
                continue;
            }

            var m = Regex.Match(line, @"^\s*class\s+""?([^""{]+)""?.*$");
            if (m.Success)
            {
                var logicalName = m.Groups[1].Value.Trim();
                if (line.Contains("{")) skippingClassBlock = true;
                var id = SanId(logicalName);
                outLines.Add($"[{logicalName}] as {id}");
                continue;
            }

            outLines.Add(line);
        }

        return string.Join("\n", outLines);
    }

    /// <summary>
    /// Returns true if the component diagram is likely malformed or missing key elements.
    /// </summary>
    private static bool IncludesAuth(string? puml)
        => !string.IsNullOrWhiteSpace(puml) &&
           Regex.IsMatch(puml, @"Authentication|Security", RegexOptions.IgnoreCase);

    /// <summary>
    /// Returns true when the component diagram appears to miss actors/packages/components.
    /// </summary>
    private static bool CompLooksThin(string? puml)
        => string.IsNullOrWhiteSpace(puml) ||
           !Regex.IsMatch(puml, @"actor\s+\w", RegexOptions.IgnoreCase) ||
           !Regex.IsMatch(puml, @"package\s+\""?Application\""?|component", RegexOptions.IgnoreCase);

    /// <summary>
    /// Returns true when the class diagram appears to miss any class declarations.
    /// </summary>
    private static bool ClassLooksThin(string? puml)
        => string.IsNullOrWhiteSpace(puml) ||
           !Regex.IsMatch(puml, @"class\s+\w", RegexOptions.IgnoreCase);

    /// <summary>
    /// Sanitizes an identifier for PlantUML labels (replace non-word chars with underscores).
    /// </summary>
    private static string San(string name)
        => Regex.Replace(name ?? "", @"[^\w]", "_");

    /// <summary>
    /// Same as <see cref="San(string)"/>, kept for readability where an ID is expected.
    /// </summary>
    private static string SanId(string name) => San(name);


    // ---------- Repo/IO utilities ----------


    /// <summary>
    /// Walks up from <paramref name="start"/> until a directory containing a .git folder or a .sln file is found.
    /// Returns <paramref name="start"/> if no repo root could be located.
    /// </summary>
    private static string FindRepoRoot(string start)
    {
        var dir = new DirectoryInfo(start);
        while (dir != null)
        {
            try
            {
                if (Directory.Exists(Path.Combine(dir.FullName, ".git")) ||
                    Directory.EnumerateFiles(dir.FullName, "*.sln").Any())
                {
                    return dir.FullName;
                }
            }
            catch { }
            dir = dir.Parent;
        }
        return start;
    }

    /// <summary>
    /// Prints a compact directory tree for debugging when no controllers are found.
    /// </summary>
    private static void PrintDirectoryTree(string path, int depth = 2)
    {
        void PrintDir(string p, int level)
        {
            if (level < 0) return;
            try
            {
                var di = new DirectoryInfo(p);
                Console.WriteLine(new string(' ', (2 - level) * 2) + $"[DIR] {di.Name}");
                if (level == 0) return;
                foreach (var d in di.GetDirectories().OrderBy(x => x.Name))
                    Console.WriteLine(new string(' ', (2 - level + 1) * 2) + $"[D] {d.Name}");
                foreach (var f in di.GetFiles().OrderBy(x => x.Name).Take(20))
                    Console.WriteLine(new string(' ', (2 - level + 1) * 2) + $"[F] {f.Name}");
            }
            catch (Exception e) { Console.WriteLine($"Unable to list {p}: {e.Message}"); }
        }
        PrintDir(path, depth);
    }
}
