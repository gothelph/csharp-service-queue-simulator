using System.Globalization;
using System.Text;
using System.Text.Json;

Console.OutputEncoding = Encoding.UTF8;
if (args.Length < 2 || args[0] is "--help" or "-h")
{
    Console.WriteLine("dotnet run -- arrivals.json <операторы> [операторы ...] [--details]");
    return args is ["-h"] or ["--help"] ? 0 : 2;
}

try
{
    var details = args[^1] == "--details";
    var desks = args.Skip(1).Take(args.Length - (details ? 2 : 1)).Select(ReadDesks).Distinct().ToArray();
    if (desks.Length == 0)
        throw new InvalidDataException("Укажите хотя бы один вариант числа операторов.");
    using var source = File.OpenRead(args[0]);
    var requests = JsonSerializer.Deserialize<Request[]>(source, JsonSerializerOptions.Web);
    if (requests is not { Length: >= 1 and <= 100_000 } ||
        requests.Any(item => item is null || string.IsNullOrWhiteSpace(item.Id) ||
            item.Arrival is < 0 or > 1_000_000_000 || item.Service is < 1 or > 1_000_000_000) ||
        requests.Select(item => item.Id).Distinct(StringComparer.Ordinal).Count() != requests.Length)
        throw new InvalidDataException("Проверьте уникальные ID, время прибытия и длительность обслуживания.");

    var reports = desks.Select(count => Simulation.Run(requests, count, details)).ToArray();
    Console.WriteLine(JsonSerializer.Serialize(reports, new JsonSerializerOptions(JsonSerializerOptions.Web)
    {
        WriteIndented = true
    }));
    return 0;
}
catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or
                              InvalidDataException or JsonException)
{
    Console.Error.WriteLine($"Ошибка симуляции — {error.Message}");
    return 1;
}

static int ReadDesks(string text) =>
    int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var result) && result is >= 1 and <= 32
        ? result : throw new ArgumentException("Число операторов должно быть от 1 до 32.");

sealed record Request(string Id, int Arrival, int Service, int Priority);
sealed record Served(string Id, int Desk, long Start, long Finish, long Wait);
sealed record Report(int Desks, int Requests, long Elapsed, double AverageWait, long P95Wait,
                     long MaximumWait, int PeakQueue, double Utilization, Served[]? Details);

static class Simulation
{
    public static Report Run(Request[] requests, int desks, bool showDetails)
    {
        var incoming = requests.Select((request, position) => (Request: request, Order: position))
            .OrderBy(item => item.Request.Arrival).ThenBy(item => item.Order).ToArray();
        var available = new PriorityQueue<int, int>();
        for (var number = 1; number <= desks; number++)
            available.Enqueue(number, number);
        var busy = new PriorityQueue<int, (long Finish, int Desk)>();
        var waiting = new PriorityQueue<Request, (long Priority, int Arrival, int Order)>();
        var arrivals = 0;
        var served = new List<Served>(requests.Length);
        var peak = 0;
        long end = incoming[0].Request.Arrival;

        while (arrivals < incoming.Length || busy.Count > 0)
        {
            var nextArrival = arrivals < incoming.Length ? incoming[arrivals].Request.Arrival : long.MaxValue;
            var nextFinish = busy.TryPeek(out _, out var completion) ? completion.Finish : long.MaxValue;
            var now = Math.Min(nextArrival, nextFinish);

            while (busy.TryPeek(out _, out completion) && completion.Finish == now)
            {
                var free = busy.Dequeue();
                available.Enqueue(free, free);
            }
            while (arrivals < incoming.Length && incoming[arrivals].Request.Arrival == now)
            {
                var item = incoming[arrivals++];
                waiting.Enqueue(item.Request, (-(long)item.Request.Priority, item.Request.Arrival, item.Order));
            }
            while (available.Count > 0 && waiting.TryDequeue(out var request, out _))
            {
                var desk = available.Dequeue();
                var finish = now + request.Service;
                busy.Enqueue(desk, (finish, desk));
                served.Add(new Served(request.Id, desk, now, finish, now - request.Arrival));
                end = Math.Max(end, finish);
            }
            peak = Math.Max(peak, waiting.Count);
        }

        var waits = served.Select(item => item.Wait).Order().ToArray();
        var elapsed = end - incoming[0].Request.Arrival;
        var worked = requests.Sum(request => (long)request.Service);
        var percentile = (95 * waits.Length + 99) / 100 - 1;
        return new Report(desks, requests.Length, elapsed, waits.Average(), waits[percentile],
            waits[^1], peak, worked / ((double)elapsed * desks), showDetails ? served.ToArray() : null);
    }
}
