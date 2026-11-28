
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;

class Program
{
    private const string ProjectKey = "CA2SPACECW";

    // Reporting period (Irish time, GMT).
    private static readonly DateTimeOffset PeriodStart =
        new(2026, 11, 8, 0, 0, 0, TimeSpan.Zero);

    // Exclusive end: includes all of 16 November.
    private static readonly DateTimeOffset PeriodEnd =
        new(2026, 11, 17, 0, 0, 0, TimeSpan.Zero);

    private static readonly string[] Statuses =
    {
        "Backlog",
        "To Do",
        "In Progress",
        "Testing",
        "Done"
    };

    private static readonly HttpClient Client = new();

    static async Task Main(string[] args)
    {
        // Check command-line argument.
        if (args.Length != 1 ||
            !args[0].StartsWith(
                ProjectKey + "-",
                StringComparison.OrdinalIgnoreCase) ||
            !int.TryParse(args[0].Substring(
                Math.Min(args[0].Length, ProjectKey.Length + 1)),
                out _))
        {
            Console.WriteLine("Invalid or missing work item key.");
            Console.WriteLine();
            Console.WriteLine("Usage:");
            Console.WriteLine("dotnet run -- CA2SPACECW-8");
            return;
        }

        string issueKey = args[0].ToUpperInvariant();

        string baseUrl = Environment.GetEnvironmentVariable("JIRA_BASE_URL") ?? "";
        string email = Environment.GetEnvironmentVariable("JIRA_EMAIL") ?? "";
        string apiToken = Environment.GetEnvironmentVariable("JIRA_API_TOKEN") ?? "";

        if (string.IsNullOrWhiteSpace(baseUrl) ||
            string.IsNullOrWhiteSpace(email) ||
            string.IsNullOrWhiteSpace(apiToken))
        {
            Console.WriteLine("Missing Jira credentials.");
            Console.WriteLine("Set JIRA_BASE_URL, JIRA_EMAIL and JIRA_API_TOKEN.");
            return;
        }

        baseUrl = baseUrl.TrimEnd('/');

        string credentials = Convert.ToBase64String(
            Encoding.UTF8.GetBytes($"{email}:{apiToken}")
        );

        Client.BaseAddress = new Uri(baseUrl + "/");

        Client.DefaultRequestHeaders.Authorization =
            new AuthenticationHeaderValue("Basic", credentials);

        Client.DefaultRequestHeaders.Accept.Add(
            new MediaTypeWithQualityHeaderValue("application/json")
        );

        try
        {
            Console.WriteLine($"Retrieving work item {issueKey}...");

            List<Issue> issues = await GetIssues(issueKey);

            if (issues.Count == 0)
            {
                Console.WriteLine($"Work item {issueKey} not found.");
                return;
            }

            Console.WriteLine($"Found {issues.Count} work item.");
            Console.WriteLine("Retrieving changelog...\n");

            foreach (Issue issue in issues)
            {
                await CalculateDurations(issue);
            }

            DisplayResults(issues);
        }
        catch (Exception ex)
        {
            Console.WriteLine($"\nERROR: {ex.Message}");
        }
    }

    // ---------------------------------------------------------
    // Retrieve one work item using JQL
    // ---------------------------------------------------------

    static async Task<List<Issue>> GetIssues(string issueKey)
    {
        List<Issue> issues = new();

        string nextPageToken = "";

        do
        {
            var requestBody = new
            {
                jql = $"project = {ProjectKey} AND key = {issueKey} AND created < \"2026-11-17 00:00\" ORDER BY created ASC",
                maxResults = 100,
                fields = new[] { "summary", "status", "created" },
                nextPageToken = string.IsNullOrEmpty(nextPageToken)
                    ? null
                    : nextPageToken
            };

            string json = JsonSerializer.Serialize(requestBody);

            using HttpContent content = new StringContent(
                json,
                Encoding.UTF8,
                "application/json"
            );

            using HttpResponseMessage response = await Client.PostAsync(
                "rest/api/3/search/jql",
                content
            );

            string responseText = await response.Content.ReadAsStringAsync();

            if (!response.IsSuccessStatusCode)
            {
                throw new Exception(
                    $"Jira search failed: {response.StatusCode}\n{responseText}"
                );
            }

            using JsonDocument document = JsonDocument.Parse(responseText);

            JsonElement root = document.RootElement;

            foreach (JsonElement item in root.GetProperty("issues").EnumerateArray())
            {
                JsonElement fields = item.GetProperty("fields");

                Issue issue = new()
                {
                    Key = item.GetProperty("key").GetString() ?? "",
                    Summary = fields.GetProperty("summary").GetString() ?? "",
                    CurrentStatus = fields.GetProperty("status")
                        .GetProperty("name").GetString() ?? "",
                    Created = DateTimeOffset.Parse(
                        fields.GetProperty("created").GetString()!
                    )
                };

                issues.Add(issue);
            }

            nextPageToken = root.TryGetProperty(
                "nextPageToken", out JsonElement token)
                ? token.GetString() ?? ""
                : "";

        } while (!string.IsNullOrEmpty(nextPageToken));

        return issues;
    }

    // ---------------------------------------------------------
    // Retrieve complete changelog for an issue
    // ---------------------------------------------------------

    static async Task<List<StatusChange>> GetChangelog(string issueKey)
    {
        List<StatusChange> changes = new();

        int startAt = 0;
        int maxResults = 100;

        while (true)
        {
            string url =
                $"rest/api/3/issue/{issueKey}/changelog" +
                $"?startAt={startAt}&maxResults={maxResults}";

            using HttpResponseMessage response = await Client.GetAsync(url);

            string responseText = await response.Content.ReadAsStringAsync();

            if (!response.IsSuccessStatusCode)
            {
                throw new Exception(
                    $"Changelog failed for {issueKey}: " +
                    $"{response.StatusCode}\n{responseText}"
                );
            }

            using JsonDocument document = JsonDocument.Parse(responseText);

            JsonElement root = document.RootElement;

            JsonElement histories = root.GetProperty("values");

            foreach (JsonElement history in histories.EnumerateArray())
            {
                DateTimeOffset created = DateTimeOffset.Parse(
                    history.GetProperty("created").GetString()!
                );

                foreach (JsonElement item in history
                    .GetProperty("items").EnumerateArray())
                {
                    string field = item.GetProperty("field").GetString() ?? "";

                    if (field.Equals("status",
                        StringComparison.OrdinalIgnoreCase))
                    {
                        string fromStatus =
                            item.TryGetProperty("fromString", out JsonElement from)
                                ? from.GetString() ?? ""
                                : "";

                        string toStatus =
                            item.TryGetProperty("toString", out JsonElement to)
                                ? to.GetString() ?? ""
                                : "";

                        changes.Add(new StatusChange
                        {
                            Date = created,
                            From = fromStatus,
                            To = toStatus
                        });
                    }
                }
            }

            int total = root.GetProperty("total").GetInt32();

            startAt += histories.GetArrayLength();

            if (startAt >= total || histories.GetArrayLength() == 0)
                break;
        }

        return changes;
    }

    // ---------------------------------------------------------
    // Calculate time spent in each status within the period
    // ---------------------------------------------------------

    static async Task CalculateDurations(Issue issue)
    {
        // Ignore work items created at or after the period ends.
        if (issue.Created >= PeriodEnd)
            return;

        List<StatusChange> changes = await GetChangelog(issue.Key);

        // Ensure chronological order.
        changes = changes.OrderBy(c => c.Date).ToList();

        DateTimeOffset lastChange = issue.Created;

        // Determine the initial status.
        string currentStatus = changes.Count > 0
            ? changes[0].From
            : issue.CurrentStatus;

        foreach (StatusChange change in changes)
        {
            // No need to process changes beyond the reporting period.
            if (change.Date >= PeriodEnd)
            {
                AddDuration(
                    issue,
                    currentStatus,
                    lastChange,
                    PeriodEnd
                );

                return;
            }

            AddDuration(
                issue,
                currentStatus,
                lastChange,
                change.Date
            );

            currentStatus = change.To;
            lastChange = change.Date;
        }

        // Include time spent in the final status up to the period end.
        AddDuration(
            issue,
            currentStatus,
            lastChange,
            PeriodEnd
        );
    }

    // ---------------------------------------------------------
    // Add only the overlapping portion of a status interval
    // ---------------------------------------------------------

    static void AddDuration(
        Issue issue,
        string status,
        DateTimeOffset intervalStart,
        DateTimeOffset intervalEnd)
    {
        // Clip the interval to the reporting period.
        DateTimeOffset start = intervalStart < PeriodStart
            ? PeriodStart
            : intervalStart;

        DateTimeOffset end = intervalEnd > PeriodEnd
            ? PeriodEnd
            : intervalEnd;

        if (end <= start)
            return;

        int index = Array.FindIndex(
            Statuses,
            s => s.Equals(status, StringComparison.OrdinalIgnoreCase)
        );

        if (index >= 0)
        {
            issue.Durations[index] += (end - start).TotalHours;
        }
    }

    // ---------------------------------------------------------
    // Display results
    // ---------------------------------------------------------

    static void DisplayResults(List<Issue> issues)
    {
        Console.WriteLine();

        Console.ForegroundColor = ConsoleColor.Green;

        Console.WriteLine(
            $"Reporting period: {PeriodStart:dd/MM/yyyy HH:mm} " +
            $"to {PeriodEnd.AddMinutes(-1):dd/MM/yyyy HH:mm}"
        );

        Console.ResetColor();

        if (issues.Count == 0)
        {
            Console.WriteLine("No work items found.");
            return;
        }

        // Work Item width: description + 8.
        int nameWidth = issues[0].Key.Length + 3 +
                        issues[0].Summary.Length + 8;

        // Status column width: heading + 2.
        int[] columnWidths = Statuses
            .Select(s => s.Length + 2)
            .ToArray();

        // Account for displayed numeric values.
        for (int i = 0; i < Statuses.Length; i++)
        {
            columnWidths[i] = Math.Max(
                columnWidths[i],
                8
            );
        }

        // Header.
        Console.ForegroundColor = ConsoleColor.Red;

        Console.Write("Work Item".PadRight(nameWidth));

        Console.ForegroundColor = ConsoleColor.Blue;

        for (int i = 0; i < Statuses.Length; i++)
        {
            Console.Write(Statuses[i].PadLeft(columnWidths[i]));
        }

        Console.WriteLine();

        Console.WriteLine(new string('-', nameWidth +
            columnWidths.Sum()));

        // Work items.
        foreach (Issue issue in issues)
        {
            Console.ForegroundColor = ConsoleColor.DarkYellow;

            string workItem = $"{issue.Key} - {issue.Summary}";

            Console.Write(workItem.PadRight(nameWidth));

            Console.ForegroundColor = ConsoleColor.White;

            for (int i = 0; i < Statuses.Length; i++)
            {
                string value = issue.Durations[i].ToString("F2");

                Console.Write(value.PadLeft(columnWidths[i]));
            }

            Console.WriteLine();
        }

        Console.ResetColor();

        Console.WriteLine();

        Console.WriteLine(
            $"Total work items: {issues.Count}"
        );
    }
}

// =============================================================
// Classes
// =============================================================

class Issue
{
    public string Key { get; set; } = "";

    public string Summary { get; set; } = "";

    public string CurrentStatus { get; set; } = "";

    public DateTimeOffset Created { get; set; }

    public double[] Durations { get; set; } = new double[5];
}

class StatusChange
{
    public DateTimeOffset Date { get; set; }

    public string From { get; set; } = "";

    public string To { get; set; } = "";
}

