using System.Security.Claims;
using System.Text.Json;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using NpgsqlTypes;
using Nunam.API.Auth;
using Nunam.API.Contracts;
using Nunam.Core.Data;
using Nunam.Core.Entities;
using Nunam.Core.Management;

namespace Nunam.API.Endpoints
{
    /// <summary>
    /// How much space each folder under a machine's watch folders takes, summed from the indexed files:
    /// excluded folders and anything outside the watch folders aren't counted.
    /// </summary>
    public static class DiskUsageEndpoints
    {
        private const int ListedEntries = 200;
        private const int NestedEntries = 16;
        private const int ListedTypes = 30;
        private const int MaxLargest = 200;

        public static IEndpointRouteBuilder MapDiskUsageEndpoints(this IEndpointRouteBuilder app)
        {
            var usage = app.MapGroup("/api/usage");
            usage.MapGet("/", GetAsync)
                .WithSummary("A folder's entries by size, two levels deep, and its space by file extension.");
            usage.MapGet("/largest", LargestAsync)
                .WithSummary("The largest files under a folder.");
            return app;
        }

        private static async Task<Results<Ok<DiskUsage>, NotFound, ValidationProblem>> GetAsync(
            Guid machineId, string? path, ClaimsPrincipal user, MachineScope scope, NunamDbContext db, CancellationToken cancellationToken)
        {
            if (await MachineAsync(user, scope, db, machineId, cancellationToken) is not { } machine) return TypedResults.NotFound();

            if (string.IsNullOrEmpty(path))
            {
                var entries = new List<UsageEntry>();
                foreach (var root in machine.Roots)
                {
                    var folder = await FolderAsync(db, machineId, Folder.Of(root), withTypes: false, cancellationToken);
                    var nested = folder.Entries.Take(NestedEntries).Select(e => e with { Entries = null, Rest = null }).ToList();
                    var items = folder.Entries.Count + (folder.Rest?.Items ?? 0);
                    var dominant = folder.Entries.GroupBy(e => e.FileType).MaxBy(g => g.Sum(e => e.Bytes))?.Key;
                    entries.Add(new UsageEntry(root, true, folder.Bytes, folder.Files, dominant, null, nested, RestOf(items, folder.Bytes, folder.Files, nested)));
                }
                var types = await TypesAsync(db, machineId, [.. machine.Roots.Select(Folder.Of)], cancellationToken);
                return TypedResults.Ok(new DiskUsage(
                    machineId, machine.Name, null, null, Folder.SeparatorOf(machine.Roots.FirstOrDefault() ?? "/"),
                    entries.Sum(e => e.Bytes), entries.Sum(e => e.Files),
                    [.. entries.OrderByDescending(e => e.Bytes)], null, types.Listed, types.Others));
            }

            if (machine.RootOf(path) is not { } owningRoot) return OutsideRoots();
            var current = Folder.Of(path);
            var result = await FolderAsync(db, machineId, current, withTypes: true, cancellationToken);
            return TypedResults.Ok(new DiskUsage(
                machineId, machine.Name, current.Path, owningRoot, current.Separator,
                result.Bytes, result.Files, result.Entries, result.Rest, result.Types, result.OtherTypes));
        }

        private static async Task<Results<Ok<List<SearchResult>>, NotFound, ValidationProblem>> LargestAsync(
            Guid machineId, string? path, int? limit, ClaimsPrincipal user, MachineScope scope, NunamDbContext db, CancellationToken cancellationToken)
        {
            if (await MachineAsync(user, scope, db, machineId, cancellationToken) is not { } machine) return TypedResults.NotFound();

            Folder[] folders;
            if (string.IsNullOrEmpty(path)) folders = [.. machine.Roots.Select(Folder.Of)];
            else if (machine.RootOf(path) is null) return OutsideRoots();
            else folders = [Folder.Of(path)];
            if (folders.Length == 0) return TypedResults.Ok(new List<SearchResult>());

            var take = Math.Clamp(limit ?? 50, 1, MaxLargest);
            var (where, parameters) = InFolders(machineId, folders);
            var sql = $"SELECT f.id AS \"Value\" FROM files f WHERE {where} ORDER BY f.size_bytes DESC NULLS LAST LIMIT {take}";
            var ids = await db.Database.SqlQueryRaw<Guid>(sql, parameters).ToListAsync(cancellationToken);

            var files = await db.Files
                .Where(f => ids.Contains(f.Id))
                .Select(f => new SearchResult(
                    f.Id, f.FileName, f.Path, f.Machine.Name, f.FileType, f.Extension, f.SizeBytes, f.FileModifiedAt,
                    null, f.Description, f.DescriptionModel, f.PreviewImage != null, null, null, f.Safety))
                .ToListAsync(cancellationToken);
            return TypedResults.Ok(files.OrderByDescending(f => f.SizeBytes ?? 0).ToList());
        }

        private sealed record MachineInfo(string Name, List<string> Roots)
        {
            public string? RootOf(string path) => Roots.FirstOrDefault(r => Folder.Of(r).Contains(path));
        }

        /// <summary>The machine with its watch folders, leaving out any inside another so nothing counts twice; null if the user can't see it.</summary>
        private static async Task<MachineInfo?> MachineAsync(
            ClaimsPrincipal user, MachineScope scope, NunamDbContext db, Guid machineId, CancellationToken cancellationToken)
        {
            if (await scope.VisibleMachineIdsAsync(user, cancellationToken) is { } visible && !visible.Contains(machineId)) return null;
            var machine = await db.Machines
                .Where(m => m.Id == machineId)
                .Select(m => new { m.Name, WatchPaths = db.IndexerStatus.Where(s => s.MachineId == m.Id).Select(s => s.WatchPaths).FirstOrDefault() })
                .FirstOrDefaultAsync(cancellationToken);
            if (machine is null) return null;

            var reported = machine.WatchPaths is null
                ? []
                : (JsonSerializer.Deserialize<List<WatchPathReport>>(machine.WatchPaths, RemoteIndexerSettings.Json) ?? []).Select(w => w.Path).Distinct().ToList();
            var roots = reported.Where(r => !reported.Any(o => o != r && Folder.Of(o).Contains(r))).ToList();
            return new MachineInfo(machine.Name, roots);
        }

        private sealed record FolderResult(long Bytes, int Files, List<UsageEntry> Entries, UsageRest? Rest, List<UsageType> Types, UsageRest? OtherTypes);

        private sealed class EntryRow
        {
            public string A { get; set; } = default!;
            public bool ADir { get; set; }
            public long ABytes { get; set; }
            public int AFiles { get; set; }
            public int AItems { get; set; }
            public string AType { get; set; } = default!;
            public string? B { get; set; }
            public bool? BDir { get; set; }
            public long Bytes { get; set; }
            public int Files { get; set; }
            public Guid? Id { get; set; }
            public string? FileType { get; set; }
            public long TBytes { get; set; }
            public int TFiles { get; set; }
            public int TItems { get; set; }
        }

        private sealed class TypeRow
        {
            public string Extension { get; set; } = default!;
            public string FileType { get; set; } = default!;
            public long Bytes { get; set; }
            public int Files { get; set; }
        }

        /// <summary>
        /// The folder's largest entries, each folder among them with its own largest entries, from one
        /// pass over the folder's range of the path index.
        /// </summary>
        private static async Task<FolderResult> FolderAsync(NunamDbContext db, Guid machineId, Folder folder, bool withTypes, CancellationToken cancellationToken)
        {
            var (where, parameters) = InFolders(machineId, [folder]);
            var sep = new NpgsqlParameter("sep", NpgsqlDbType.Text) { Value = folder.Separator };
            var skip = new NpgsqlParameter("skip", NpgsqlDbType.Integer) { Value = folder.Prefix.Length };
            var scoped = $"""
                WITH s AS (
                    SELECT f.id, coalesce(f.size_bytes, 0) AS size, f.file_type, substr(f.path, @skip + 1) AS rest
                    FROM files f WHERE {where}
                ), p AS (
                    SELECT id, size, file_type, split_part(rest, @sep, 1) AS a, strpos(rest, @sep) > 0 AS a_dir,
                           CASE WHEN strpos(rest, @sep) > 0 THEN substr(rest, strpos(rest, @sep) + 1) END AS rest2
                    FROM s
                )
                """;

            var entriesSql = $"""
                {scoped}, q AS (
                    SELECT id, size, file_type, a, a_dir, split_part(rest2, @sep, 1) AS b, strpos(rest2, @sep) > 0 AS b_dir FROM p
                ), d AS (
                    SELECT a, a_dir, b, b_dir, file_type, sum(size) AS bytes, count(*) AS files,
                           (array_agg(id) FILTER (WHERE NOT coalesce(b_dir, a_dir)))[1] AS id
                    FROM q GROUP BY a, a_dir, b, b_dir, file_type
                ), g AS (
                    SELECT a, a_dir, b, b_dir, sum(bytes)::bigint AS bytes, sum(files)::int AS files,
                           (array_agg(id) FILTER (WHERE id IS NOT NULL))[1] AS id,
                           (array_agg(file_type ORDER BY bytes DESC))[1] AS file_type
                    FROM d GROUP BY a, a_dir, b, b_dir
                ), at AS (
                    SELECT a, a_dir, (array_agg(file_type ORDER BY bytes DESC))[1] AS a_type
                    FROM (SELECT a, a_dir, file_type, sum(bytes) AS bytes FROM d GROUP BY a, a_dir, file_type) x
                    GROUP BY a, a_dir
                ), r AS (
                    SELECT g.*, at.a_type, sum(bytes) OVER w AS a_bytes, sum(files) OVER w AS a_files, count(*) OVER w AS a_items,
                           row_number() OVER (PARTITION BY g.a, g.a_dir ORDER BY bytes DESC, b) AS bn
                    FROM g JOIN at ON at.a = g.a AND at.a_dir = g.a_dir
                    WINDOW w AS (PARTITION BY g.a, g.a_dir)
                ), t AS (
                    SELECT r.*, dense_rank() OVER (ORDER BY a_bytes DESC, a, a_dir) AS an,
                           sum(bytes) OVER () AS t_bytes, sum(files) OVER () AS t_files
                    FROM r
                ), u AS (
                    SELECT t.*, max(an) OVER () AS t_items FROM t
                )
                SELECT a, a_dir, a_bytes::bigint AS a_bytes, a_files::int AS a_files, a_items::int AS a_items, a_type,
                       b, b_dir, bytes, files, id, file_type,
                       t_bytes::bigint AS t_bytes, t_files::int AS t_files, t_items::int AS t_items
                FROM u WHERE an <= {ListedEntries} AND bn <= {NestedEntries}
                """;
            var rows = await db.Database.SqlQueryRaw<EntryRow>(entriesSql, [.. parameters, sep, skip]).ToListAsync(cancellationToken);

            var totals = rows.Count == 0 ? (Bytes: 0L, Files: 0, Items: 0) : (Bytes: rows[0].TBytes, Files: rows[0].TFiles, Items: rows[0].TItems);

            var entries = rows
                .GroupBy(r => (r.A, r.ADir))
                .Select(g =>
                {
                    var first = g.First();
                    if (!first.ADir)
                    {
                        return new UsageEntry(first.A, false, first.ABytes, first.AFiles, ParseType(first.AType), first.Id, null, null);
                    }
                    var nested = g
                        .Select(r => r.BDir == true
                            ? new UsageEntry(r.B!, true, r.Bytes, r.Files, ParseType(r.FileType), null, null, null)
                            : new UsageEntry(r.B!, false, r.Bytes, r.Files, ParseType(r.FileType), r.Id, null, null))
                        .OrderByDescending(e => e.Bytes)
                        .ToList();
                    return new UsageEntry(first.A, true, first.ABytes, first.AFiles, ParseType(first.AType), null, nested, RestOf(first.AItems, first.ABytes, first.AFiles, nested));
                })
                .OrderByDescending(e => e.Bytes)
                .ToList();

            var (types, otherTypes) = withTypes ? await TypesAsync(db, machineId, [folder], cancellationToken) : ([], null);
            return new FolderResult(totals.Bytes, totals.Files, entries, RestOf(totals.Items, totals.Bytes, totals.Files, entries), types, otherTypes);
        }

        private static async Task<(List<UsageType> Listed, UsageRest? Others)> TypesAsync(
            NunamDbContext db, Guid machineId, Folder[] folders, CancellationToken cancellationToken)
        {
            if (folders.Length == 0) return ([], null);
            var (where, parameters) = InFolders(machineId, folders);
            var sql = $"""
                SELECT lower(coalesce(f.extension, '')) AS extension, f.file_type,
                       coalesce(sum(f.size_bytes), 0)::bigint AS bytes, count(*)::int AS files
                FROM files f WHERE {where}
                GROUP BY 1, 2
                """;
            var rows = await db.Database.SqlQueryRaw<TypeRow>(sql, parameters).ToListAsync(cancellationToken);

            // An extension can be read as more than one type; it is listed under the one most of its space has.
            var merged = rows
                .GroupBy(r => r.Extension)
                .Select(g => new UsageType(g.Key, ParseType(g.MaxBy(r => r.Bytes)!.FileType), g.Sum(r => r.Bytes), g.Sum(r => r.Files)))
                .OrderByDescending(t => t.Bytes)
                .ToList();
            var listed = merged.Take(ListedTypes).ToList();
            var rest = merged.Skip(ListedTypes).ToList();
            return (listed, rest.Count == 0 ? null : new UsageRest(rest.Count, rest.Sum(t => t.Bytes), rest.Sum(t => t.Files)));
        }

        /// <summary>Rows under any of the folders, each as a range of the byte-ordered path index.</summary>
        private static (string Where, NpgsqlParameter[] Parameters) InFolders(Guid machineId, Folder[] folders)
        {
            var parameters = new List<NpgsqlParameter> { new("machine", NpgsqlDbType.Uuid) { Value = machineId } };
            var ranges = new List<string>();
            for (var i = 0; i < folders.Length; i++)
            {
                parameters.Add(new NpgsqlParameter($"lo{i}", NpgsqlDbType.Text) { Value = folders[i].Prefix });
                parameters.Add(new NpgsqlParameter($"hi{i}", NpgsqlDbType.Text) { Value = folders[i].UpperBound });
                ranges.Add($"(f.path COLLATE \"C\" >= @lo{i} AND f.path COLLATE \"C\" < @hi{i})");
            }
            return ($"f.machine_id = @machine AND ({string.Join(" OR ", ranges)})", [.. parameters]);
        }

        private static UsageRest? RestOf(int items, long bytes, int files, List<UsageEntry> listed) =>
            items <= listed.Count ? null : new UsageRest(items - listed.Count, bytes - listed.Sum(e => e.Bytes), files - listed.Sum(e => e.Files));

        private static FileType ParseType(string? value) => Enum.TryParse<FileType>(value, out var type) ? type : FileType.Other;

        private static ValidationProblem OutsideRoots() =>
            TypedResults.ValidationProblem(new Dictionary<string, string[]> { ["path"] = ["The folder isn't under one of the machine's watch folders."] });

        /// <summary>A folder path as stored by its machine's indexer, with that machine's separator.</summary>
        private sealed record Folder(string Path, string Separator)
        {
            public static Folder Of(string path)
            {
                var separator = SeparatorOf(path);
                var trimmed = path.Length > 1 && path.EndsWith(separator, StringComparison.Ordinal) && !IsDriveRoot(path) ? path[..^1] : path;
                return new Folder(trimmed, separator);
            }

            public static string SeparatorOf(string path) => path.Contains('\\') ? "\\" : "/";

            private static bool IsDriveRoot(string path) => path.Length == 3 && path[1] == ':';

            public string Prefix => Path.EndsWith(Separator, StringComparison.Ordinal) ? Path : Path + Separator;

            /// <summary>The first string after every path under the folder, in byte order.</summary>
            public string UpperBound => Prefix[..^1] + (char)(Separator[0] + 1);

            public bool Contains(string path)
            {
                var other = Of(path);
                return other.Path == Path || other.Path.StartsWith(Prefix, StringComparison.Ordinal);
            }
        }
    }
}
