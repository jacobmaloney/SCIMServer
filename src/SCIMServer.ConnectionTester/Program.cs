using System.Text;
using System.Text.Json;
using SCIMServer.Core.Services;

namespace SCIMServer.ConnectionTester;

/// <summary>
/// The connection test as one program with nothing to install: it reads a plan file
/// (everything about the target except the secret), asks for the secret, runs the same
/// layer-by-layer test as the portal's Connection Tester, and writes a report file that
/// can be sent back. Exit code: 0 passed, 1 warnings, 2 failed, 3 could not start.
/// </summary>
public static class Program
{
    private const string DefaultPlanName = "plan.json";
    private const string SecretVariable = "SCIM_TEST_SECRET";

    public static async Task<int> Main(string[] args)
    {
        Console.OutputEncoding = Encoding.UTF8;
        var pause = !args.Contains("--no-pause") && !Console.IsInputRedirected;
        var code = 3;
        try
        {
            code = await RunAsync(args.Where(a => a != "--no-pause").ToArray());
        }
        catch (Exception ex)
        {
            Console.WriteLine();
            Console.WriteLine($"The tester itself failed: {ex.GetType().Name}: {ex.Message}");
        }
        if (pause)
        {
            Console.WriteLine();
            Console.Write("Press Enter to close.");
            Console.ReadLine();
        }
        return code;
    }

    private static async Task<int> RunAsync(string[] args)
    {
        Console.WriteLine($"SCIM Connection Tester {ScimProbeReport.ToolVersionText}");
        Console.WriteLine();

        if (args.Any(a => a is "--help" or "-h" or "/?"))
        {
            PrintHelp();
            return 0;
        }

        var folder = AppContext.BaseDirectory;

        if (args.Length > 0 && args[0] == "--new-plan")
        {
            var target = Path.GetFullPath(args.Length > 1 ? args[1] : Path.Combine(folder, DefaultPlanName));
            if (File.Exists(target))
            {
                Console.WriteLine($"A plan already exists at {target}. It was not changed.");
                return 3;
            }
            await File.WriteAllTextAsync(target, PlanTemplate());
            Console.WriteLine($"Wrote an empty plan to {target}. Fill it in, then run this program again.");
            return 0;
        }

        // ---- the plan --------------------------------------------------------------
        var planPath = args.Length > 0 ? Path.GetFullPath(args[0]) : Path.Combine(folder, DefaultPlanName);
        ScimProbePlan plan;
        if (File.Exists(planPath))
        {
            var loaded = LoadPlan(planPath);
            if (loaded == null) return 3;
            plan = loaded;
            Console.WriteLine($"Plan:     {planPath}");
        }
        else if (args.Length > 0)
        {
            Console.WriteLine($"There is no plan file at {planPath}.");
            return 3;
        }
        else if (Console.IsInputRedirected)
        {
            Console.WriteLine($"There is no {DefaultPlanName} beside this program, and no keyboard to ask on. Run with --new-plan to create one.");
            return 3;
        }
        else
        {
            Console.WriteLine($"There is no {DefaultPlanName} beside this program, so the details are asked here.");
            Console.WriteLine();
            plan = AskForPlan();
            var savePath = Path.Combine(folder, DefaultPlanName);
            try
            {
                await File.WriteAllTextAsync(savePath, JsonSerializer.Serialize(plan, ScimProbeReport.Json));
                Console.WriteLine($"Saved these answers (without the secret) to {savePath} for the next run.");
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Console.WriteLine($"Could not save the answers for next time ({ex.Message}). The test still runs.");
            }
        }

        if (string.IsNullOrWhiteSpace(plan.BaseUrl))
        {
            Console.WriteLine("The plan has no baseUrl. Add the SCIM base address and run again.");
            return 3;
        }

        Console.WriteLine($"Target:   {plan.BaseUrl}");
        Console.WriteLine($"Sign-in:  {ScimProbeReport.DescribeSignIn(plan)}");
        Console.WriteLine($"Records:  {(plan.HideRecordContents ? "contents hidden in the report" : "CONTENTS INCLUDED in the report (hideRecordContents is false)")}");
        if (!string.IsNullOrWhiteSpace(plan.Note)) Console.WriteLine($"Note:     {plan.Note}");
        Console.WriteLine();

        // ---- the secret: typed here, never written anywhere ----------------------------
        var secret = string.Empty;
        var prompt = plan.SecretPrompt;
        if (prompt != null)
        {
            secret = Environment.GetEnvironmentVariable(SecretVariable) ?? string.Empty;
            if (secret.Length > 0)
            {
                Console.WriteLine($"{prompt}: taken from the {SecretVariable} environment variable.");
            }
            else
            {
                secret = ReadSecret($"{prompt} (not shown, not saved): ");
                if (secret.Length == 0)
                {
                    Console.WriteLine("Nothing was entered, so there is nothing to sign in with.");
                    return 3;
                }
            }
            Console.WriteLine();
        }

        // ---- run ---------------------------------------------------------------------
        using var cancel = new CancellationTokenSource();
        Console.CancelKeyPress += (_, e) =>
        {
            e.Cancel = true;   // finish the report instead of dying mid-step
            cancel.Cancel();
            Console.WriteLine();
            Console.WriteLine("Stopping after the current step...");
        };

        Console.WriteLine("Running. Each step can take up to " + plan.TimeoutSeconds + " seconds. Ctrl+C stops early and still writes the report.");
        Console.WriteLine();

        var started = DateTime.UtcNow;
        var number = 0;
        var steps = await new ScimConnectionProbe().RunAsync(
            plan.ToRequest(secret),
            onStepStarted: name =>
            {
                // A "working on it" line that the result overwrites; only on a real screen.
                if (!Console.IsOutputRedirected) Console.Write($"      ...   {name}");
                return Task.CompletedTask;
            },
            onStepFinished: step =>
            {
                number++;
                var time = step.Outcome == ScimProbeOutcome.Skipped ? "" : $"  {step.ElapsedMs:N0} ms";
                var line = $"{number,2}. [{ScimProbeReport.Label(step.Outcome)}] {step.Name}{time}";
                if (!Console.IsOutputRedirected) { Console.Write('\r'); line = line.PadRight(70); }
                Console.WriteLine(line);
                if (step.Outcome is ScimProbeOutcome.Failed or ScimProbeOutcome.Warning)
                    foreach (var detail in step.Details) Console.WriteLine($"      {detail}");
                return Task.CompletedTask;
            },
            ct: cancel.Token);
        var finished = DateTime.UtcNow;

        var report = ScimProbeReport.Create(plan, steps, started, finished);

        Console.WriteLine();
        Console.WriteLine($"RESULT: {report.Verdict}");
        Console.WriteLine();

        // ---- the report --------------------------------------------------------------
        var name = $"scim-test-{Safe(Environment.MachineName)}-{started.ToLocalTime():yyyyMMdd-HHmmss}";
        var written = WriteReport(report, folder, name) ?? WriteReport(report, Environment.CurrentDirectory, name)
            ?? WriteReport(report, Path.GetTempPath(), name);
        if (written == null)
        {
            Console.WriteLine("The report could not be written to this folder, the current folder or the temp folder. It follows here instead:");
            Console.WriteLine();
            Console.WriteLine(report.ToText());
        }
        else
        {
            Console.WriteLine("Report written:");
            Console.WriteLine($"  {written}.txt    (to read)");
            Console.WriteLine($"  {written}.json   (send this one back)");
            Console.WriteLine(plan.HideRecordContents
                ? "Neither file contains the secret, an access token, or the contents of any record."
                : "Neither file contains the secret or an access token. They DO contain record contents, which may be personal data.");
        }

        return report.Outcome switch
        {
            ScimProbeOutcome.Passed => 0,
            ScimProbeOutcome.Warning => 1,
            _ => 2
        };
    }

    private static string? WriteReport(ScimProbeReport report, string folder, string name)
    {
        try
        {
            var stem = Path.Combine(folder, name);
            File.WriteAllText(stem + ".json", report.ToJson());
            File.WriteAllText(stem + ".txt", report.ToText());
            return stem;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static ScimProbePlan? LoadPlan(string path)
    {
        string text;
        try
        {
            text = File.ReadAllText(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Console.WriteLine($"The plan at {path} could not be read: {ex.Message}");
            return null;
        }

        try
        {
            // A plan must not carry a secret. One that does is still run, but the value is
            // ignored and the person is told, so it gets removed from the file.
            using var doc = JsonDocument.Parse(text, new JsonDocumentOptions
            {
                CommentHandling = JsonCommentHandling.Skip,
                AllowTrailingCommas = true
            });
            if (doc.RootElement.ValueKind == JsonValueKind.Object)
            {
                foreach (var property in doc.RootElement.EnumerateObject())
                {
                    if (ScimProbePlan.SecretNames.Contains(property.Name, StringComparer.OrdinalIgnoreCase)
                        && property.Value.ValueKind == JsonValueKind.String
                        && !string.IsNullOrEmpty(property.Value.GetString()))
                    {
                        Console.WriteLine($"WARNING: the plan file contains \"{property.Name}\". Secrets do not belong in the plan; it is ignored. Remove it from the file.");
                    }
                }
            }
            var plan = JsonSerializer.Deserialize<ScimProbePlan>(text, ScimProbeReport.Json);
            if (plan == null) Console.WriteLine($"The plan at {path} is empty.");
            return plan;
        }
        catch (JsonException ex)
        {
            Console.WriteLine($"The plan at {path} is not valid JSON: {ex.Message}");
            return null;
        }
    }

    private static ScimProbePlan AskForPlan()
    {
        var plan = new ScimProbePlan();
        plan.BaseUrl = Ask("SCIM base address (for example https://host/scim/v2)");
        Console.WriteLine("How does it sign in?");
        Console.WriteLine("  1  OAuth client id and secret (a token address issues a short-lived token)");
        Console.WriteLine("  2  Bearer token (one fixed key)");
        Console.WriteLine("  3  User name and password");
        Console.WriteLine("  4  Nothing");
        plan.SignIn = Ask("Choose 1 to 4", "1") switch
        {
            "2" => ScimProbeAuth.Bearer,
            "3" => ScimProbeAuth.Basic,
            "4" => ScimProbeAuth.None,
            _ => ScimProbeAuth.OAuthClientCredentials
        };
        if (plan.SignIn == ScimProbeAuth.OAuthClientCredentials)
        {
            plan.TokenUrl = Ask("Token address");
            plan.ClientId = Ask("Client id");
            plan.Scope = Ask("Scope (Enter for none)", "");
        }
        else if (plan.SignIn == ScimProbeAuth.Basic)
        {
            plan.Username = Ask("User name");
        }
        Console.WriteLine();
        return plan;
    }

    private static string Ask(string question, string? fallback = null)
    {
        while (true)
        {
            Console.Write(fallback is { Length: > 0 } ? $"{question} [{fallback}]: " : $"{question}: ");
            var answer = (Console.ReadLine() ?? string.Empty).Trim();
            if (answer.Length > 0) return answer;
            if (fallback != null) return fallback;
        }
    }

    /// <summary>Reads a line without showing it. Falls back to a plain read when there is no keyboard (piped input).</summary>
    private static string ReadSecret(string prompt)
    {
        Console.Write(prompt);
        if (Console.IsInputRedirected) return (Console.ReadLine() ?? string.Empty).Trim();

        var typed = new StringBuilder();
        while (true)
        {
            var key = Console.ReadKey(intercept: true);
            if (key.Key == ConsoleKey.Enter) break;
            if (key.Key == ConsoleKey.Backspace)
            {
                if (typed.Length > 0) typed.Length--;
                continue;
            }
            if (!char.IsControl(key.KeyChar)) typed.Append(key.KeyChar);
        }
        Console.WriteLine($"({typed.Length} characters entered)");
        return typed.ToString().Trim();
    }

    private static string Safe(string value)
    {
        var cleaned = new string(value.Select(c => char.IsLetterOrDigit(c) || c is '-' or '_' ? c : '-').ToArray());
        return cleaned.Length == 0 ? "machine" : cleaned;
    }

    private static string PlanTemplate() => """
        {
          // The SCIM base address, without a trailing resource name.
          "baseUrl": "https://host.example.com/scim/v2",

          // One of: OAuthClientCredentials, Bearer, Basic, None.
          "signIn": "OAuthClientCredentials",

          // Used with OAuthClientCredentials.
          "tokenUrl": "https://login.example.com/oauth2/token",
          "clientId": "",
          "scope": "",

          // Used with Basic.
          "username": "",

          // Longest any one step may take, in seconds.
          "timeoutSeconds": 120,

          "ignoreCertificateErrors": false,
          "useSystemProxy": true,

          // true: the report shows attribute names and value kinds only, never record contents.
          "hideRecordContents": true,

          // Free text, copied into the report.
          "note": ""

          // No secret goes in this file. The program asks for it when it runs.
        }
        """.Replace("\n        ", "\n").TrimStart() + Environment.NewLine;

    private static void PrintHelp()
    {
        Console.WriteLine("Tests a connection from this machine to a SCIM system, one layer at a time,");
        Console.WriteLine("and writes a report that can be sent back.");
        Console.WriteLine();
        Console.WriteLine("  ScimConnectionTester                 use plan.json beside the program, or ask");
        Console.WriteLine("  ScimConnectionTester <plan file>     use that plan");
        Console.WriteLine("  ScimConnectionTester --new-plan      write an empty plan.json to fill in");
        Console.WriteLine("  --no-pause                           do not wait for Enter at the end");
        Console.WriteLine();
        Console.WriteLine("The secret (token, password or client secret) is typed when asked and is never");
        Console.WriteLine($"saved. For an unattended run, set the {SecretVariable} environment variable instead.");
        Console.WriteLine();
        Console.WriteLine("Exit code: 0 passed, 1 warnings, 2 failed, 3 could not start.");
    }
}
