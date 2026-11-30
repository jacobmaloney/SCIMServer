using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace SCIMServer.Core.Services
{
    /// <summary>
    /// What to test, as a file one person writes and another runs. It holds everything
    /// except the secret (token, password or client secret): the person running the test
    /// types that, and it is never written to a plan or a report.
    /// </summary>
    public class ScimProbePlan
    {
        public string BaseUrl { get; set; } = string.Empty;
        public ScimProbeAuth SignIn { get; set; } = ScimProbeAuth.OAuthClientCredentials;
        public string TokenUrl { get; set; } = string.Empty;
        public string ClientId { get; set; } = string.Empty;
        public string Scope { get; set; } = string.Empty;
        public string Username { get; set; } = string.Empty;
        public int TimeoutSeconds { get; set; } = 120;
        public bool IgnoreCertificateErrors { get; set; }
        public bool UseSystemProxy { get; set; } = true;
        public bool HideRecordContents { get; set; } = true;

        /// <summary>A free line the plan's author can use ("ticket 1234, run on the sync server").</summary>
        public string Note { get; set; } = string.Empty;

        /// <summary>Names a plan must not carry. A file that has one is still run; the value is ignored and reported.</summary>
        public static readonly string[] SecretNames = { "token", "password", "clientSecret", "secret", "bearerToken" };

        public ScimProbeRequest ToRequest(string secret) => new()
        {
            BaseUrl = BaseUrl,
            Auth = SignIn,
            TokenUrl = TokenUrl,
            ClientId = ClientId,
            Scope = Scope,
            Username = Username,
            Token = SignIn == ScimProbeAuth.Bearer ? secret : string.Empty,
            Password = SignIn == ScimProbeAuth.Basic ? secret : string.Empty,
            ClientSecret = SignIn == ScimProbeAuth.OAuthClientCredentials ? secret : string.Empty,
            TimeoutSeconds = TimeoutSeconds,
            IgnoreCertificateErrors = IgnoreCertificateErrors,
            UseSystemProxy = UseSystemProxy,
            HideRecordContents = HideRecordContents
        };

        /// <summary>What the person running the test is asked to type for this sign-in method; null when nothing is needed.</summary>
        public string? SecretPrompt => SignIn switch
        {
            ScimProbeAuth.Bearer => "Bearer token",
            ScimProbeAuth.Basic => $"Password for {(string.IsNullOrWhiteSpace(Username) ? "the user" : Username)}",
            ScimProbeAuth.OAuthClientCredentials => "Client secret",
            _ => null
        };
    }

    /// <summary>
    /// One finished test: where it ran, what it was asked to test (no secret), and every
    /// step. Written as a single file so it can be sent back and read on another machine.
    /// </summary>
    public class ScimProbeReport
    {
        public const string Kind = "scim-connection-test-report";

        public string ReportKind { get; set; } = Kind;
        public string ToolVersion { get; set; } = string.Empty;
        public DateTime StartedUtc { get; set; }
        public DateTime FinishedUtc { get; set; }
        public long TotalMs { get; set; }
        public string MachineName { get; set; } = string.Empty;
        public string OperatingSystem { get; set; } = string.Empty;
        public string Runtime { get; set; } = string.Empty;
        public string LocalTimeZone { get; set; } = string.Empty;
        public ScimProbePlan Plan { get; set; } = new();
        public bool RecordContentsHidden { get; set; }
        public string Verdict { get; set; } = string.Empty;
        public ScimProbeOutcome Outcome { get; set; }
        public List<ScimProbeStep> Steps { get; set; } = new();

        public static readonly JsonSerializerOptions Json = new()
        {
            WriteIndented = true,
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            PropertyNameCaseInsensitive = true,
            ReadCommentHandling = JsonCommentHandling.Skip,
            AllowTrailingCommas = true,
            DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
            Converters = { new JsonStringEnumConverter() }
        };

        public static string ToolVersionText =>
            typeof(ScimProbeReport).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion?.Split('+')[0]
            ?? typeof(ScimProbeReport).Assembly.GetName().Version?.ToString()
            ?? "unknown";

        public static ScimProbeReport Create(ScimProbePlan plan, IEnumerable<ScimProbeStep> steps, DateTime startedUtc, DateTime finishedUtc)
        {
            var list = steps.ToList();
            var (outcome, verdict) = Summarize(list);
            return new ScimProbeReport
            {
                ToolVersion = ToolVersionText,
                StartedUtc = startedUtc,
                FinishedUtc = finishedUtc,
                TotalMs = (long)(finishedUtc - startedUtc).TotalMilliseconds,
                MachineName = Environment.MachineName,
                OperatingSystem = RuntimeInformation.OSDescription,
                Runtime = RuntimeInformation.FrameworkDescription,
                LocalTimeZone = TimeZoneInfo.Local.DisplayName,
                Plan = plan,
                RecordContentsHidden = plan.HideRecordContents,
                Verdict = verdict,
                Outcome = outcome,
                Steps = list
            };
        }

        /// <summary>The one-line result of a run: the first step that failed, or that everything passed.</summary>
        public static (ScimProbeOutcome Outcome, string Verdict) Summarize(IReadOnlyList<ScimProbeStep> steps)
        {
            var firstFailure = steps.FirstOrDefault(s => s.Outcome == ScimProbeOutcome.Failed);
            if (firstFailure != null)
            {
                var index = steps.ToList().IndexOf(firstFailure);
                var before = index == 0 ? "It is the first step."
                    : steps.Take(index).All(s => s.Outcome != ScimProbeOutcome.Skipped) ? "Every step before it worked."
                    : "Steps before it worked or were not needed.";
                return (ScimProbeOutcome.Failed, $"Failed at: {firstFailure.Name}. {before}");
            }
            if (steps.Any(s => s.Outcome == ScimProbeOutcome.Warning))
                return (ScimProbeOutcome.Warning, "Connected, with warnings. Read the steps marked Warning.");
            return (ScimProbeOutcome.Passed, "Every step passed. This machine can reach the system and read from it with this credential.");
        }

        public string ToJson() => JsonSerializer.Serialize(this, Json);

        public static ScimProbeReport? FromJson(string json) => JsonSerializer.Deserialize<ScimProbeReport>(json, Json);

        /// <summary>The same report as plain text, for reading in a console, an editor or an e-mail.</summary>
        public string ToText()
        {
            var text = new StringBuilder();
            text.AppendLine("SCIM connection test report");
            text.AppendLine("===========================");
            text.AppendLine($"Result:        {Verdict}");
            text.AppendLine($"Target:        {Plan.BaseUrl}");
            text.AppendLine($"Sign-in:       {DescribeSignIn(Plan)}");
            if (!string.IsNullOrWhiteSpace(Plan.Note)) text.AppendLine($"Note:          {Plan.Note}");
            text.AppendLine($"Run on:        {MachineName} ({OperatingSystem})");
            text.AppendLine($"Started:       {StartedUtc:yyyy-MM-dd HH:mm:ss} UTC ({LocalTimeZone})");
            text.AppendLine($"Took:          {TotalMs:N0} ms");
            text.AppendLine($"Step limit:    {Plan.TimeoutSeconds} seconds; proxy {(Plan.UseSystemProxy ? "as this machine is configured" : "not used")}; certificate errors {(Plan.IgnoreCertificateErrors ? "ignored" : "stop the test")}");
            text.AppendLine($"Record data:   {(RecordContentsHidden ? "hidden (attribute names and value kinds only)" : "INCLUDED - this file may contain personal data")}");
            text.AppendLine($"Tool version:  {ToolVersion}");
            text.AppendLine();

            var number = 0;
            foreach (var step in Steps)
            {
                number++;
                var time = step.Outcome == ScimProbeOutcome.Skipped ? "" : $"  {step.ElapsedMs:N0} ms";
                text.AppendLine($"{number,2}. [{Label(step.Outcome)}] {step.Name}{time}");
                if (!string.IsNullOrEmpty(step.Target)) text.AppendLine($"      {step.Target}");
                foreach (var line in step.Details)
                    foreach (var part in line.Split('\n')) text.AppendLine($"      {part.TrimEnd('\r')}");
                if (step.Headers.Count > 0)
                {
                    text.AppendLine("      Response headers:");
                    foreach (var header in step.Headers.OrderBy(h => h.Key, StringComparer.OrdinalIgnoreCase))
                        text.AppendLine($"        {header.Key}: {header.Value}");
                }
                if (!string.IsNullOrEmpty(step.Body))
                {
                    text.AppendLine("      Server's answer:");
                    foreach (var part in step.Body.Split('\n')) text.AppendLine($"        {part.TrimEnd('\r')}");
                }
                text.AppendLine();
            }
            return text.ToString();
        }

        public static string Label(ScimProbeOutcome outcome) => outcome switch
        {
            ScimProbeOutcome.Passed => "PASS",
            ScimProbeOutcome.Warning => "WARN",
            ScimProbeOutcome.Failed => "FAIL",
            _ => "SKIP"
        };

        public static string DescribeSignIn(ScimProbePlan plan) => plan.SignIn switch
        {
            ScimProbeAuth.Bearer => "bearer token",
            ScimProbeAuth.Basic => $"user name and password (user {plan.Username})",
            ScimProbeAuth.OAuthClientCredentials => $"OAuth client credentials (token URL {plan.TokenUrl}, client id {plan.ClientId}{(string.IsNullOrWhiteSpace(plan.Scope) ? "" : $", scope {plan.Scope}")})",
            _ => "none"
        };
    }
}
