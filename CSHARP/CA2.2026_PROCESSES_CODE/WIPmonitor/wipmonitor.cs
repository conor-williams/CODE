
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;

class Program
{
    // Jira configuration
    public static string JIRA_BASE_URL {get;set;} = Environment.GetEnvironmentVariable("JIRA_BASE_URL") ?? "";

    public static string JIRA_EMAIL {get;set;} = Environment.GetEnvironmentVariable("JIRA_EMAIL") ?? "";
    public static string JIRA_API_TOKEN {get;set;} = Environment.GetEnvironmentVariable("JIRA_API_TOKEN") ?? "";

    private const string PROJECT_KEY = "CA2SPACECW";

    // Reporting period (Irish local time = UTC during November)
    private static readonly DateTimeOffset StartDate =
        new(2026, 11, 8, 0, 0, 0, TimeSpan.Zero);

    private static readonly DateTimeOffset EndDate =
        new(2026, 11, 16, 23, 59, 0, TimeSpan.Zero);

    private const int INTERVAL_HOURS = 1;

    record StatusChange(
        DateTimeOffset When,
        string FromStatus,
        int HistoryOrder,
        int ItemOrder
    );

    record JiraIssue(
        string Key,
        DateTimeOffset Created,
        string CurrentStatus,
        List<StatusChange> Changes
    );

    record Snapshot(
        DateTimeOffset Time,
        int Todo,
        int InProgress,
        int Testing
    );

    static async Task Main()
    {
        try
        {
            using HttpClient client = new();

            string credentials = Convert.ToBase64String(
                Encoding.ASCII.GetBytes(
                    $"{JIRA_EMAIL}:{JIRA_API_TOKEN}"
                )
            );

            client.BaseAddress = new Uri(JIRA_BASE_URL);
            client.DefaultRequestHeaders.Authorization =
                new AuthenticationHeaderValue("Basic", credentials);

            client.DefaultRequestHeaders.Accept.Add(
                new MediaTypeWithQualityHeaderValue("application/json")
            );

            Console.ForegroundColor = ConsoleColor.Blue;
            Console.WriteLine("\n--- JIRA HOURLY WIP REPORT ---\n");
            Console.ResetColor();

            Console.WriteLine($"Project: {PROJECT_KEY}");
            Console.WriteLine($"From: {StartDate:yyyy-MM-dd HH:mm}");
            Console.WriteLine($"To:   {EndDate:yyyy-MM-dd HH:mm}");
            Console.WriteLine();

            // Retrieve all project issues
            List<JiraIssue> issues =
                await GetAllIssues(client);

            Console.WriteLine(
                $"\nRetrieved {issues.Count} work items."
            );

            // Create hourly snapshot times
            List<DateTimeOffset> snapshots = new();

            for (DateTimeOffset time = StartDate;
                 time <= EndDate;
                 time = time.AddHours(INTERVAL_HOURS))
            {
                snapshots.Add(time);
            }

            Console.WriteLine(
                $"Generating {snapshots.Count} hourly snapshots..."
            );

            // Counts: To Do, In Progress, Testing
            int[][] counts = snapshots
                .Select(_ => new int[3])
                .ToArray();

            // Reconstruct each issue's historical status
            foreach (JiraIssue issue in issues)
            {
                List<StatusChange> changes = issue.Changes
                    .OrderByDescending(c => c.When)
                    .ThenByDescending(c => c.HistoryOrder)
                    .ThenByDescending(c => c.ItemOrder)
                    .ToList();

                string status = issue.CurrentStatus;
                int changeIndex = 0;

                // Work backwards through the hourly snapshots
                for (int i = snapshots.Count - 1; i >= 0; i--)
                {
                    DateTimeOffset snapshotTime = snapshots[i];

                    // Issue did not exist yet
                    if (issue.Created > snapshotTime)
                        continue;

                    // Reverse every status transition after this snapshot
                    while (changeIndex < changes.Count &&
                           changes[changeIndex].When > snapshotTime)
                    {
                        status = changes[changeIndex].FromStatus;
                        changeIndex++;
                    }

                    // Count the issue in its historical column
                    if (status.Equals(
                        "To Do",
                        StringComparison.OrdinalIgnoreCase))
                    {
                        counts[i][0]++;
                    }
                    else if (status.Equals(
                        "In Progress",
                        StringComparison.OrdinalIgnoreCase))
                    {
                        counts[i][1]++;
                    }
                    else if (status.Equals(
                        "Testing",
                        StringComparison.OrdinalIgnoreCase))
                    {
                        counts[i][2]++;
                    }
                }
            }

            // Build output rows
            List<Snapshot> results = new();

            for (int i = 0; i < snapshots.Count; i++)
            {
                results.Add(new Snapshot(
                    snapshots[i],
                    counts[i][0],
                    counts[i][1],
                    counts[i][2]
                ));
            }

            // Save CSV
            string fileName = "wip-hourly.csv";

            List<string> csv = new()
            {
                "DateTime,To Do,In Progress,Testing"
            };

            foreach (Snapshot row in results)
            {
                csv.Add(
                    $"{row.Time:yyyy-MM-dd HH:mm}," +
                    $"{row.Todo}," +
                    $"{row.InProgress}," +
                    $"{row.Testing}"
                );
            }

            File.WriteAllLines(fileName, csv);

            // Display results
            Console.ForegroundColor = ConsoleColor.Blue;

            Console.WriteLine(
                "\n--- HOURLY WIP SNAPSHOTS ---\n"
            );

            Console.ResetColor();

            Console.WriteLine(
                $"{"Date / Time",-20}" +
                $"{"To Do",8}" +
                $"{"In Progress",14}" +
                $"{"Testing",10}"
            );

            Console.WriteLine(new string('-', 52));

            foreach (Snapshot row in results)
            {
                Console.WriteLine(
                    $"{row.Time:dd/MM HH:mm}           " +
                    $"{row.Todo,5}" +
                    $"{row.InProgress,14}" +
                    $"{row.Testing,10}"
                );
            }

            Console.ForegroundColor = ConsoleColor.Blue;

            Console.WriteLine("\n--- REPORT COMPLETE ---");

            Console.ResetColor();

            Console.WriteLine(
                $"\nSnapshots generated: {results.Count}"
            );

            Console.WriteLine(
                $"CSV saved: {Path.GetFullPath(fileName)}"
            );
        }
        catch (Exception ex)
        {
            Console.ForegroundColor = ConsoleColor.Red;
            Console.WriteLine($"\nError: {ex.Message}");
            Console.ResetColor();
        }
    }

    // Retrieve all issues using JQL pagination
    static async Task<List<JiraIssue>> GetAllIssues(
        HttpClient client)
    {
        List<JiraIssue> issues = new();

        string? nextPageToken = null;

        string jql =
            $"project = {PROJECT_KEY} ORDER BY key ASC";

        do
        {
            Dictionary<string, object?> request = new()
            {
                ["jql"] = jql,
                ["maxResults"] = 100,
                ["fields"] = new[] { "created", "status" }
            };

            if (nextPageToken != null)
                request["nextPageToken"] = nextPageToken;

            string json = await PostJson(
                client,
                "rest/api/3/search/jql",
                request
            );

            using JsonDocument doc = JsonDocument.Parse(json);

            JsonElement root = doc.RootElement;

            JsonElement issueArray =
                root.GetProperty("issues");

            foreach (JsonElement item in issueArray.EnumerateArray())
            {
                string key =
                    item.GetProperty("key").GetString()!;

                JsonElement fields =
                    item.GetProperty("fields");

                DateTimeOffset created =
                    DateTimeOffset.Parse(
                        fields.GetProperty("created").GetString()!,
                        CultureInfo.InvariantCulture
                    );

                string currentStatus =
                    fields.GetProperty("status")
                          .GetProperty("name")
                          .GetString()!;

                Console.WriteLine($"Reading {key}...");

                List<StatusChange> changes =
                    await GetChangelog(client, key);

                issues.Add(new JiraIssue(
                    key,
                    created,
                    currentStatus,
                    changes
                ));
            }

            nextPageToken =
                root.TryGetProperty(
                    "nextPageToken",
                    out JsonElement token)
                && token.ValueKind == JsonValueKind.String
                    ? token.GetString()
                    : null;

        } while (nextPageToken != null);

        return issues;
    }

    // Retrieve the complete changelog for one issue
    static async Task<List<StatusChange>> GetChangelog(
        HttpClient client,
        string issueKey)
    {
        List<StatusChange> changes = new();

        int startAt = 0;
        int historyOrder = 0;

        while (true)
        {
            string endpoint =
                $"rest/api/3/issue/{Uri.EscapeDataString(issueKey)}/changelog" +
                $"?startAt={startAt}&maxResults=100";

            string json = await GetJson(client, endpoint);

            using JsonDocument doc = JsonDocument.Parse(json);

            JsonElement root = doc.RootElement;

            JsonElement histories =
                root.GetProperty("values");

            int pageCount = histories.GetArrayLength();

            if (pageCount == 0)
                break;

            foreach (JsonElement history in histories.EnumerateArray())
            {
                DateTimeOffset changedAt =
                    DateTimeOffset.Parse(
                        history.GetProperty("created").GetString()!,
                        CultureInfo.InvariantCulture
                    );

                JsonElement items =
                    history.GetProperty("items");

                int itemOrder = 0;

                foreach (JsonElement item in items.EnumerateArray())
                {
                    string? field =
                        item.TryGetProperty(
                            "field",
                            out JsonElement fieldElement)
                        ? fieldElement.GetString()
                        : null;

                    if (field?.Equals(
                        "status",
                        StringComparison.OrdinalIgnoreCase) == true)
                    {
                        string? fromStatus =
                            item.TryGetProperty(
                                "fromString",
                                out JsonElement fromElement)
                            ? fromElement.GetString()
                            : null;

                        if (fromStatus == null)
                        {
                            throw new Exception(
                                $"Missing previous status in " +
                                $"changelog for {issueKey}."
                            );
                        }

                        changes.Add(new StatusChange(
                            changedAt,
                            fromStatus,
                            historyOrder,
                            itemOrder
                        ));
                    }

                    itemOrder++;
                }

                historyOrder++;
            }

            bool isLast =
                root.TryGetProperty(
                    "isLast",
                    out JsonElement lastElement)
                && lastElement.GetBoolean();

            startAt += pageCount;

            if (isLast)
                break;
        }

        return changes;
    }

    static async Task<string> GetJson(
        HttpClient client,
        string endpoint)
    {
        using HttpResponseMessage response =
            await client.GetAsync(endpoint);

        string content =
            await response.Content.ReadAsStringAsync();

        if (!response.IsSuccessStatusCode)
        {
            throw new Exception(
                $"Jira API error {(int)response.StatusCode}: {content}"
            );
        }

        return content;
    }

    static async Task<string> PostJson(
        HttpClient client,
        string endpoint,
        object data)
    {
        string json = JsonSerializer.Serialize(data);

        using StringContent content = new(
            json,
            Encoding.UTF8,
            "application/json"
        );

        using HttpResponseMessage response =
            await client.PostAsync(endpoint, content);

        string responseText =
            await response.Content.ReadAsStringAsync();

        if (!response.IsSuccessStatusCode)
        {
            throw new Exception(
                $"Jira API error {(int)response.StatusCode}: " +
                responseText
            );
        }

        return responseText;
    }
}

