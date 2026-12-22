using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Numerics;
using System.Text;
using System.Text.RegularExpressions;

namespace AssettoServer.Server.Ai.Physics;

public readonly record struct RaceGridPose(Vector3 Position, Quaternion Orientation)
{
    internal static RaceGridPose FromMatrix(Matrix4x4 matrix)
    {
        if (!Matrix4x4.Decompose(matrix, out _, out var orientation, out var position)
            || !float.IsFinite(position.LengthSquared()) || !float.IsFinite(orientation.LengthSquared()))
            throw new InvalidDataException("AC grid transform could not be decomposed");
        return new RaceGridPose(position, Quaternion.Normalize(orientation));
    }
}

internal readonly record struct RaceWheelCollider(Vector3 Center, float Radius);

internal sealed class RacePhysicsAsset
{
    private const string Magic = "ASRPHY01";
    private const int Version = 8;
    private const int HillclimbVersion = 9;

    public required IReadOnlyList<RaceGridPose> Grid { get; init; }
    public required IReadOnlyList<RaceRoutePoint> RouteSurface { get; init; }
    public required IReadOnlyList<Kn5Triangle> TrackTriangles { get; init; }
    public required IReadOnlyList<Kn5Triangle> TrackBarrierTriangles { get; init; }
    public required IReadOnlyDictionary<string, Vector3[]> CarColliderVertices { get; init; }
    public required IReadOnlyDictionary<string, RaceWheelCollider[]> CarWheelColliders { get; init; }
    public required IReadOnlyDictionary<string, float> CarProtocolReferenceHeights { get; init; }
    public RaceHillclimbCourse? Hillclimb { get; init; }

    public static RacePhysicsAsset Load(string path)
    {
        using var file = File.OpenRead(path);
        using var compressed = new BrotliStream(file, CompressionMode.Decompress);
        using var reader = new BinaryReader(compressed, Encoding.UTF8);
        if (Encoding.ASCII.GetString(reader.ReadBytes(Magic.Length)) != Magic)
            throw new InvalidDataException($"Invalid race physics asset: {path}");
        int version = reader.ReadInt32();
        if (version is not (Version or HillclimbVersion))
            throw new InvalidDataException($"Unsupported race physics asset version: {path}");

        var grid = new RaceGridPose[ReadCount(reader, 254, "grid")];
        for (int i = 0; i < grid.Length; i++)
            grid[i] = new RaceGridPose(ReadVector3(reader), ReadQuaternion(reader));

        var routeSurface = new RaceRoutePoint[ReadCount(reader, 2_000_000, "route surface point")];
        for (int i = 0; i < routeSurface.Length; i++)
            routeSurface[i] = new RaceRoutePoint(ReadVector3(reader), reader.ReadSingle(),
                reader.ReadSingle(), ReadVector3(reader));

        var triangles = new Kn5Triangle[ReadCount(reader, 20_000_000, "track triangle")];
        for (int i = 0; i < triangles.Length; i++)
            triangles[i] = new Kn5Triangle(ReadVector3(reader), ReadVector3(reader), ReadVector3(reader));
        var barrierTriangles = new Kn5Triangle[ReadCount(reader, 20_000_000, "track barrier triangle")];
        for (int i = 0; i < barrierTriangles.Length; i++)
            barrierTriangles[i] = new Kn5Triangle(ReadVector3(reader), ReadVector3(reader), ReadVector3(reader));

        var cars = new Dictionary<string, Vector3[]>(StringComparer.OrdinalIgnoreCase);
        var wheelColliders = new Dictionary<string, RaceWheelCollider[]>(StringComparer.OrdinalIgnoreCase);
        var protocolReferenceHeights = new Dictionary<string, float>(StringComparer.OrdinalIgnoreCase);
        int carCount = ReadCount(reader, 254, "car collider");
        for (int i = 0; i < carCount; i++)
        {
            string model = reader.ReadString();
            var vertices = new Vector3[ReadCount(reader, 1_000_000, "car collider vertex")];
            for (int j = 0; j < vertices.Length; j++)
                vertices[j] = ReadVector3(reader);
            cars.Add(model, vertices);
            var wheels = new RaceWheelCollider[ReadCount(reader, 16, "car wheel collider")];
            for (int j = 0; j < wheels.Length; j++)
                wheels[j] = new RaceWheelCollider(ReadVector3(reader), reader.ReadSingle());
            wheelColliders.Add(model, wheels);
            float protocolReferenceHeight = reader.ReadSingle();
            if (!float.IsFinite(protocolReferenceHeight) || protocolReferenceHeight is < 0.05f or > 2f)
                throw new InvalidDataException($"Invalid protocol reference height for {model}: {protocolReferenceHeight}");
            protocolReferenceHeights.Add(model, protocolReferenceHeight);
        }

        var hillclimb = version == HillclimbVersion
            ? RaceHillclimbCourse.Create(routeSurface,
                ReadVector3(reader), ReadVector3(reader), ReadVector3(reader), ReadVector3(reader))
            : (RaceHillclimbCourse?)null;
        return new RacePhysicsAsset
        {
            Grid = grid,
            RouteSurface = routeSurface,
            TrackTriangles = triangles,
            TrackBarrierTriangles = barrierTriangles,
            CarColliderVertices = cars,
            CarWheelColliders = wheelColliders,
            CarProtocolReferenceHeights = protocolReferenceHeights,
            Hillclimb = hillclimb
        };
    }

    public void Save(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        using var file = File.Create(path);
        using var compressed = new BrotliStream(file, CompressionLevel.Optimal);
        using var writer = new BinaryWriter(compressed, Encoding.UTF8);
        writer.Write(Encoding.ASCII.GetBytes(Magic));
        writer.Write(Hillclimb.HasValue ? HillclimbVersion : Version);
        writer.Write(Grid.Count);
        foreach (var pose in Grid)
        {
            Write(writer, pose.Position);
            Write(writer, pose.Orientation);
        }
        writer.Write(RouteSurface.Count);
        foreach (var point in RouteSurface)
        {
            Write(writer, point.Position);
            writer.Write(point.SideLeft);
            writer.Write(point.SideRight);
            Write(writer, point.SurfaceNormal);
        }
        writer.Write(TrackTriangles.Count);
        foreach (var triangle in TrackTriangles)
        {
            Write(writer, triangle.A);
            Write(writer, triangle.B);
            Write(writer, triangle.C);
        }
        writer.Write(TrackBarrierTriangles.Count);
        foreach (var triangle in TrackBarrierTriangles)
        {
            Write(writer, triangle.A);
            Write(writer, triangle.B);
            Write(writer, triangle.C);
        }
        writer.Write(CarColliderVertices.Count);
        foreach (var (model, vertices) in CarColliderVertices.OrderBy(x => x.Key, StringComparer.OrdinalIgnoreCase))
        {
            writer.Write(model);
            writer.Write(vertices.Length);
            foreach (var vertex in vertices)
                Write(writer, vertex);
            var wheels = CarWheelColliders[model];
            writer.Write(wheels.Length);
            foreach (var wheel in wheels)
            {
                Write(writer, wheel.Center);
                writer.Write(wheel.Radius);
            }
            writer.Write(CarProtocolReferenceHeights[model]);
        }
        if (Hillclimb is { } hillclimb)
        {
            Write(writer, hillclimb.Start.Left);
            Write(writer, hillclimb.Start.Right);
            Write(writer, hillclimb.Finish.Left);
            Write(writer, hillclimb.Finish.Right);
        }
    }

    private static int ReadCount(BinaryReader reader, int maximum, string label)
    {
        int count = reader.ReadInt32();
        if (count < 0 || count > maximum)
            throw new InvalidDataException($"Invalid {label} count: {count}");
        return count;
    }

    private static Vector3 ReadVector3(BinaryReader reader) =>
        new(reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle());

    private static Quaternion ReadQuaternion(BinaryReader reader) => Quaternion.Normalize(
        new Quaternion(reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle()));

    private static void Write(BinaryWriter writer, Vector3 value)
    {
        writer.Write(value.X);
        writer.Write(value.Y);
        writer.Write(value.Z);
    }

    private static void Write(BinaryWriter writer, Quaternion value)
    {
        writer.Write(value.X);
        writer.Write(value.Y);
        writer.Write(value.Z);
        writer.Write(value.W);
    }
}

internal static partial class RacePhysicsAssetBuilder
{
    private const float GridLaunchSupportBehindMeters = 3f;
    private const float GridLaunchSupportAheadMeters = 80f;
    private const float MinimumGridLaunchSupportHalfWidthMeters = 4.5f;
    private const float MaximumGridLaunchSupportHalfWidthMeters = 12f;
    private const float GridLaunchSupportLateralMarginMeters = 3f;
    private const float GridLaunchSupportVerticalMarginMeters = 1.5f;
    private const float GridLaunchSampleHalfWidthMeters = 1.15f;
    private const float MaximumRouteGridDropMeters = 5f;
    private const float MaximumVerifiedGridDropMeters = 6f;
    private const float MaximumBuriedGridDepthMeters = 0.30f;
    private const float MaximumBridgeGridLiftMeters = 5f;
    private const float MaximumRouteGridSnapMeters = 6f;
    private const float MaximumLayoutGridSnapMeters = 3f;
    private const float MinimumGridSeparationMeters = 2f;

    [GeneratedRegex(@"^AC_START_(\d+)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex GridNodeRegex();

    [GeneratedRegex(@"^AC_PIT_(\d+)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex PitNodeRegex();

    public static RacePhysicsBuildResult Build(string assettoCorsaRoot, string track, string? trackConfig,
        IEnumerable<string> carModels, string? outputPath)
    {
        string gameRoot = Path.GetFullPath(assettoCorsaRoot);
        string trackRoot = Path.Combine(gameRoot, "content", "tracks", track);
        if (!Directory.Exists(trackRoot))
            throw new DirectoryNotFoundException($"Track is not installed: {track}");

        string modelsIni = string.IsNullOrWhiteSpace(trackConfig)
            ? Path.Combine(trackRoot, "models.ini")
            : Path.Combine(trackRoot, $"models_{trackConfig}.ini");
        bool pointToPoint = string.IsNullOrWhiteSpace(trackConfig)
                            && track.Equals("trento-bondone", StringComparison.OrdinalIgnoreCase);
        string fastLanePath = RaceRouteSurfaceBuilder.FindFastLane(trackRoot, trackConfig);
        var route = RaceRouteSurfaceBuilder.ReadSpline(fastLanePath, requireClosed: !pointToPoint);
        if (pointToPoint && !(Vector3.Distance(route[0].Position, route[^1].Position) >= 50))
            throw new InvalidDataException("Trento-Bondone requires an open hillclimb spline");
        var modelFiles = ReadModelFiles(modelsIni, trackRoot, track);
        var trackTriangles = new List<Kn5Triangle>();
        var trackBarrierTriangles = new List<Kn5Triangle>();
        var gridTransforms = new SortedDictionary<int, Matrix4x4>();
        var pitSlots = new SortedSet<int>();
        var timingMarkers = new Dictionary<string, Vector3>(StringComparer.OrdinalIgnoreCase);
        var includedMeshes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        bool touristLayout = track.Equals("ks_nordschleife", StringComparison.OrdinalIgnoreCase)
                             && string.Equals(trackConfig, "touristenfahrten", StringComparison.OrdinalIgnoreCase);
        bool nordschleifeEnduranceLayout = track.Equals("ks_nordschleife", StringComparison.OrdinalIgnoreCase)
                                          && (string.Equals(trackConfig, "endurance", StringComparison.OrdinalIgnoreCase)
                                              || string.Equals(trackConfig, "endurance_cup", StringComparison.OrdinalIgnoreCase));

        foreach (string modelFile in modelFiles)
        {
            // Kunos marks the physical GP road in this shared collision model inactive.
            // Its visible counterpart is in 18.kn5 and remains excluded from collision.
            bool includeInactiveMeshes = nordschleifeEnduranceLayout
                                         && Path.GetFileName(modelFile).Equals("19.kn5", StringComparison.OrdinalIgnoreCase);
            var data = Kn5CollisionReader.Read(modelFile, IsPhysicalTrackMesh, includeInactiveMeshes: includeInactiveMeshes);
            foreach (var mesh in data.MeshRanges)
            {
                var target = IsBarrierTrackMesh(mesh.Name) ? trackBarrierTriangles : trackTriangles;
                for (int i = mesh.TriangleStart; i < mesh.TriangleStart + mesh.TriangleCount; i++)
                    target.Add(data.Triangles[i]);
            }
            includedMeshes.UnionWith(data.MeshNames);
            foreach (var node in data.NamedTransforms)
            {
                var match = GridNodeRegex().Match(node.Name);
                if (match.Success)
                    gridTransforms.TryAdd(int.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture), node.Transform);
                else if (touristLayout && PitNodeRegex().Match(node.Name) is { Success: true } pitMatch)
                    pitSlots.Add(int.Parse(pitMatch.Groups[1].Value, CultureInfo.InvariantCulture));
                else if (pointToPoint && node.Name.StartsWith("AC_AB_", StringComparison.OrdinalIgnoreCase))
                    timingMarkers.TryAdd(node.Name, node.Transform.Translation);
            }
        }

        trackTriangles = DeduplicateTriangles(trackTriangles);
        trackBarrierTriangles = DeduplicateTriangles(trackBarrierTriangles);
        if (trackTriangles.Count == 0)
            throw new InvalidDataException($"No physical track meshes were found in {modelsIni}");
        // Keep the selected layout's raw physical road for grid grounding. A legal staggered
        // grid can extend beyond the triangle samples retained by the centreline route filter
        // (Vallelunga Classic is one stock example), even though AC_START_n is directly above
        // a valid numbered ROAD mesh.
        var layoutGridGroundingTriangles = trackTriangles;
        var routeSurface = RaceRouteSurfaceBuilder.Filter(trackTriangles, route, closed: !pointToPoint);
        trackTriangles = DeduplicateTriangles(routeSurface.Triangles);
        var routeBarriers = routeSurface.UsesSplineRibbon
            ? new RaceRouteBarrierResult([], trackBarrierTriangles.Count)
            : RaceRouteSurfaceBuilder.FilterBarriers(trackBarrierTriangles, route, closed: !pointToPoint);
        trackBarrierTriangles = DeduplicateTriangles(routeBarriers.Triangles);
        if (trackTriangles.Count == 0)
            throw new InvalidDataException($"No physical road surface matched {fastLanePath}");
        bool usesPitExitGrid = touristLayout && gridTransforms.Count == 0;
        var groundedGrid = new List<RaceGridPose>();
        List<GridPlacement> placements = [];
        string? gridLimit = null;
        if (usesPitExitGrid)
        {
            if (pitSlots.Count is < 2 or > 254 || !pitSlots.SequenceEqual(Enumerable.Range(0, pitSlots.Count)))
                throw new InvalidDataException("Touristenfahrten requires contiguous AC_PIT positions for its bot grid capacity");
            string pitLanePath = Path.Combine(Path.GetDirectoryName(fastLanePath)!, "pit_lane.ai");
            var pitLane = RaceRouteSurfaceBuilder.ReadSpline(pitLanePath, requireClosed: false);
            var pitGrid = BuildPitExitGrid(route, pitLane[^1].Position,
                pitLane[^1].Position - pitLane[^2].Position, pitSlots.Count);
            var road = routeSurface.GridGroundingTriangles;
            foreach (var pose in pitGrid)
            {
                if (!TryFindSurfaceHeight(pose.Position, pose.Position.Y, road, 1.5f, out float height))
                    throw new InvalidDataException($"No physical road under Touristenfahrten bot grid slot {groundedGrid.Count}");
                var pitExitPose = pose with { Position = pose.Position with { Y = height } };
                if (!HasGridLaunchSupport(pitExitPose, road))
                    throw new InvalidDataException($"No continuous physical launch surface for Touristenfahrten bot grid slot {groundedGrid.Count}");
                groundedGrid.Add(pitExitPose);
            }
        }
        else if (pointToPoint)
        {
            // The rear hillclimb slots are behind the beginning of fast_lane.ai.
            foreach (var (index, matrix) in gridTransforms)
            {
                if (index != groundedGrid.Count)
                    throw new InvalidDataException($"Missing hillclimb AC_START_{groundedGrid.Count}");
                var pose = RaceGridPose.FromMatrix(matrix);
                if (!(Vector3.Distance(pose.Position, route[0].Position) <= 50)
                    || !TryGroundGridPose(pose, layoutGridGroundingTriangles, 1.5f, out var hillclimbPose))
                    throw new InvalidDataException($"No physical road under hillclimb start position {index}");
                groundedGrid.Add(hillclimbPose);
            }
        }
        else
        {
            placements = GroundCircuitGrid(gridTransforms, routeSurface, layoutGridGroundingTriangles, out gridLimit);
            groundedGrid.AddRange(placements.Select(p => p.Pose));
        }

        int routeTriangleCount = trackTriangles.Count;
        trackTriangles = CheckLaunchFootprints(groundedGrid, trackTriangles, route,
            layoutGridGroundingTriangles, ref gridLimit);
        int gridLaunchSupportTriangles = trackTriangles.Count - routeTriangleCount;
        var used = placements.Take(groundedGrid.Count).ToArray();

        var colliders = new Dictionary<string, Vector3[]>(StringComparer.OrdinalIgnoreCase);
        var wheelColliders = new Dictionary<string, RaceWheelCollider[]>(StringComparer.OrdinalIgnoreCase);
        var protocolReferenceHeights = new Dictionary<string, float>(StringComparer.OrdinalIgnoreCase);
        var carCalibrations = new List<RaceCarCalibrationBuildResult>();
        foreach (string model in carModels.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            string carRoot = Path.Combine(gameRoot, "content", "cars", model);
            string colliderPath = Path.Combine(carRoot, "collider.kn5");
            if (!File.Exists(colliderPath))
                throw new FileNotFoundException($"Car has no collider.kn5: {model}", colliderPath);
            var collider = Kn5CollisionReader.Read(colliderPath, _ => true);
            var vertices = Deduplicate(collider.Vertices);
            if (vertices.Length < 4)
                throw new InvalidDataException($"Car collider has insufficient geometry: {model}");
            string visualModelPath = FindVisualModelFile(carRoot, model);
            var visualModel = Kn5CollisionReader.Read(visualModelPath, _ => false, includeTriangles: false);
            var calibration = AcCarPhysicsReader.Read(carRoot, model);
            var wheels = ReadWheelColliders(visualModel.NamedTransforms, model, calibration);
            colliders.Add(model, AlignCarCollider(vertices, collider.SingleMeshTransform, wheels));
            wheelColliders.Add(model, wheels);
            float protocolReferenceHeight = GetProtocolReferenceHeight(visualModel.NamedTransforms,
                model, calibration);
            protocolReferenceHeights.Add(model, protocolReferenceHeight);
            carCalibrations.Add(new RaceCarCalibrationBuildResult(model, wheels[0].Radius,
                wheels[2].Radius, protocolReferenceHeight, calibration.GraphicsOffset,
                calibration.Source));
        }

        RaceHillclimbCourse? hillclimb = null;
        if (pointToPoint)
        {
            if (!timingMarkers.TryGetValue("AC_AB_START_L", out var startLeft)
                || !timingMarkers.TryGetValue("AC_AB_START_R", out var startRight)
                || !timingMarkers.TryGetValue("AC_AB_FINISH_L", out var finishLeft)
                || !timingMarkers.TryGetValue("AC_AB_FINISH_R", out var finishRight))
                throw new InvalidDataException("The hillclimb requires authored AC_AB_START and AC_AB_FINISH gates");
            hillclimb = RaceHillclimbCourse.Create(route, startLeft, startRight, finishLeft, finishRight);
        }

        var asset = new RacePhysicsAsset
        {
            Grid = groundedGrid,
            RouteSurface = routeSurface.ProjectedRoute,
            TrackTriangles = trackTriangles,
            TrackBarrierTriangles = trackBarrierTriangles,
            CarColliderVertices = colliders,
            CarWheelColliders = wheelColliders,
            CarProtocolReferenceHeights = protocolReferenceHeights,
            Hillclimb = hillclimb
        };
        if (outputPath is not null) asset.Save(outputPath);
        return new RacePhysicsBuildResult(asset.Grid.Count,
            asset.TrackTriangles.Count + asset.TrackBarrierTriangles.Count, colliders.Count,
            includedMeshes.OrderBy(x => x, StringComparer.OrdinalIgnoreCase).ToArray(),
            routeSurface.SourceTriangles, asset.TrackTriangles.Count, routeSurface.CenterlineCoverage,
            routeSurface.UsesSplineRibbon, routeBarriers.SourceTriangles,
            asset.TrackBarrierTriangles.Count, used.Count(p => p.LayoutFallback),
            used.Count(p => p.Snap > 0.001f), used.Select(p => p.Snap).DefaultIfEmpty().Max(),
            gridLaunchSupportTriangles, usesPitExitGrid, carCalibrations, gridLimit, used.Count(p => p.Corrected));
    }

    internal static RaceGridPose[] BuildPitExitGrid(IReadOnlyList<RaceRoutePoint> route,
        Vector3 pitExit, Vector3 pitForward, int slotCount)
    {
        const float maximumMergeDistanceMeters = 3f;
        const float clearanceAfterMergeMeters = 100f;
        const float slotSpacingMeters = 12f;
        float closestDistanceSquared = maximumMergeDistanceMeters * maximumMergeDistanceMeters;
        int mergePoint = -1;
        for (int i = 0; i < route.Count - 1; i++)
        {
            float distanceSquared = Vector3.DistanceSquared(pitExit, route[i].Position);
            var forward = route[i + 1].Position - route[i].Position;
            if (distanceSquared < closestDistanceSquared && Vector3.Dot(forward, pitForward) > 0)
            {
                mergePoint = i;
                closestDistanceSquared = distanceSquared;
            }
        }
        if (mergePoint < 0)
            throw new InvalidDataException("Touristenfahrten pit exit does not join its fast lane in the travel direction");

        // Keep the entire single-file grid beyond the pit merge, with pole furthest ahead.
        var grid = new RaceGridPose[slotCount];
        int slot = slotCount - 1;
        float remaining = clearanceAfterMergeMeters;
        for (int i = mergePoint; i < route.Count - 1 && slot >= 0; i++)
        {
            var segment = route[i + 1].Position - route[i].Position;
            float length = segment.Length();
            if (length < 1e-4f)
                continue;
            while (remaining <= length && slot >= 0)
            {
                var position = route[i].Position + segment * (remaining / length);
                var orientation = Quaternion.CreateFromAxisAngle(Vector3.UnitY, MathF.Atan2(segment.X, segment.Z));
                grid[slot--] = new RaceGridPose(position, orientation);
                remaining += slotSpacingMeters;
            }
            remaining -= length;
        }
        if (slot >= 0)
            throw new InvalidDataException("Touristenfahrten has insufficient fast lane after the pit exit for its bot grid");
        return grid;
    }

    internal static IReadOnlyList<string> ReadModelFiles(string modelsIni, string trackRoot, string track)
    {
        if (!File.Exists(modelsIni))
        {
            string fallback = Path.Combine(trackRoot, $"{track}.kn5");
            if (!File.Exists(fallback))
                throw new FileNotFoundException($"Track models file was not found: {modelsIni}");
            return [fallback];
        }

        var files = new List<string>();
        // FILE entries in DYNAMIC_OBJECT sections are optional scenery spawned by the
        // client, not part of the physical circuit. Stock Spa references two such KN5s
        // that are intentionally absent from the dedicated-server installation.
        // Keep accepting sectionless model lists for older mod tracks.
        bool isTrackModelSection = true;
        foreach (string rawLine in File.ReadLines(modelsIni))
        {
            string line = rawLine.Trim();
            if (line.StartsWith('[') && line.EndsWith(']'))
            {
                string section = line[1..^1].Trim();
                isTrackModelSection = section.Equals("MODEL", StringComparison.OrdinalIgnoreCase)
                                      || section.StartsWith("MODEL_", StringComparison.OrdinalIgnoreCase);
                continue;
            }
            if (!isTrackModelSection)
                continue;
            if (!line.StartsWith("FILE=", StringComparison.OrdinalIgnoreCase))
                continue;
            string relative = line[5..].Split(';', 2)[0].Trim();
            if (string.IsNullOrWhiteSpace(relative))
                continue;
            string fullPath = Path.GetFullPath(Path.Combine(trackRoot, relative));
            if (!fullPath.StartsWith(Path.GetFullPath(trackRoot) + Path.DirectorySeparatorChar,
                    StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException($"Track models file escapes its track directory: {relative}");
            if (!File.Exists(fullPath))
                throw new FileNotFoundException($"Track KN5 referenced by models file was not found: {relative}", fullPath);
            files.Add(fullPath);
        }
        if (files.Count == 0)
            throw new InvalidDataException($"Track models file contains no FILE entries: {modelsIni}");
        return files;
    }

    internal static bool IsPhysicalTrackMesh(string meshName)
    {
        if (meshName.Length > 0 && char.IsDigit(meshName[0]))
            return true; // AC's numbered mesh convention marks physical surfaces.

        // Some mod tracks use explicit, unnumbered collision names. Do not infer collision from a
        // surfaces.ini key: visual meshes such as curb_graph and crb-grph share those prefixes and
        // can overlap the real road badly enough to launch rigid bodies.
        return meshName.StartsWith("WALL", StringComparison.OrdinalIgnoreCase)
               || meshName.Contains("COLLIDER", StringComparison.OrdinalIgnoreCase)
               || meshName.Contains("COLLISION", StringComparison.OrdinalIgnoreCase);
    }

    internal static bool IsBarrierTrackMesh(string meshName)
    {
        int prefixLength = 0;
        while (prefixLength < meshName.Length && char.IsDigit(meshName[prefixLength]))
            prefixLength++;
        string normalized = meshName[prefixLength..];
        return normalized.StartsWith("WALL", StringComparison.OrdinalIgnoreCase)
               || normalized.Contains("COLLIDER", StringComparison.OrdinalIgnoreCase)
               || normalized.Contains("COLLISION", StringComparison.OrdinalIgnoreCase);
    }

    internal static List<Kn5Triangle> DeduplicateTriangles(IEnumerable<Kn5Triangle> triangles)
    {
        var seen = new HashSet<TriangleKey>();
        var result = new List<Kn5Triangle>();
        foreach (var triangle in triangles)
        {
            if (seen.Add(TriangleKey.FromTriangle(triangle)))
                result.Add(triangle);
        }
        return result;
    }

    private readonly record struct QuantizedVertex(long X, long Y, long Z) : IComparable<QuantizedVertex>
    {
        public int CompareTo(QuantizedVertex other)
        {
            int x = X.CompareTo(other.X);
            if (x != 0) return x;
            int y = Y.CompareTo(other.Y);
            return y != 0 ? y : Z.CompareTo(other.Z);
        }

        public static QuantizedVertex FromVector(Vector3 value) => new(
            (long)MathF.Round(value.X * 10_000),
            (long)MathF.Round(value.Y * 10_000),
            (long)MathF.Round(value.Z * 10_000));
    }

    private readonly record struct TriangleKey(QuantizedVertex A, QuantizedVertex B, QuantizedVertex C)
    {
        public static TriangleKey FromTriangle(Kn5Triangle triangle)
        {
            var vertices = new[]
            {
                QuantizedVertex.FromVector(triangle.A),
                QuantizedVertex.FromVector(triangle.B),
                QuantizedVertex.FromVector(triangle.C)
            };
            Array.Sort(vertices);
            return new TriangleKey(vertices[0], vertices[1], vertices[2]);
        }
    }

    // A single collider mesh can already be in car coordinates. On the Mustang
    // its extra scene transform puts the entire hull behind the rear axle.
    internal static Vector3[] AlignCarCollider(Vector3[] vertices, Matrix4x4? transform, RaceWheelCollider[] wheels)
    {
        if (transform is not { IsIdentity: false } matrix)
            return vertices;

        float rear = wheels.Min(w => w.Center.Z);
        float front = wheels.Max(w => w.Center.Z);
        if ((vertices.Max(v => v.Z) >= rear && vertices.Min(v => v.Z) <= front)
            || vertices.Min(v => v.Y) >= -wheels.Min(w => w.Radius)
            || !Matrix4x4.Invert(matrix, out var inverse))
            return vertices;

        // Only accept an above-ground hull whose bounds include all four wheel centres.
        var local = Array.ConvertAll(vertices, v => Vector3.Transform(v, inverse));
        if (local.Any(v => v.Y < 0 || !float.IsFinite(v.LengthSquared())))
            return vertices;
        var min = local.Aggregate(Vector3.Min);
        var max = local.Aggregate(Vector3.Max);
        return wheels.All(w => Vector3.Clamp(w.Center, min, max) == w.Center) ? local : vertices;
    }

    private static Vector3[] Deduplicate(IEnumerable<Vector3> vertices)
    {
        var seen = new HashSet<(int X, int Y, int Z)>();
        var result = new List<Vector3>();
        foreach (var vertex in vertices)
        {
            var key = ((int)MathF.Round(vertex.X * 100_000), (int)MathF.Round(vertex.Y * 100_000),
                (int)MathF.Round(vertex.Z * 100_000));
            if (seen.Add(key))
                result.Add(vertex);
        }
        return result.ToArray();
    }

    private static string FindVisualModelFile(string carRoot, string model)
    {
        string lodsPath = Path.Combine(carRoot, "lods.ini");
        if (File.Exists(lodsPath))
        {
            foreach (string rawLine in File.ReadLines(lodsPath))
            {
                string line = rawLine.Trim();
                if (!line.StartsWith("FILE=", StringComparison.OrdinalIgnoreCase))
                    continue;
                string candidate = Path.GetFullPath(Path.Combine(carRoot, line[5..].Trim()));
                if (candidate.StartsWith(Path.GetFullPath(carRoot) + Path.DirectorySeparatorChar,
                        StringComparison.OrdinalIgnoreCase) && File.Exists(candidate))
                    return candidate;
            }
        }

        string conventional = Path.Combine(carRoot, $"{model}.kn5");
        if (File.Exists(conventional))
            return conventional;
        return Directory.EnumerateFiles(carRoot, "*.kn5", SearchOption.TopDirectoryOnly)
                   .Where(path => !Path.GetFileName(path).Equals("collider.kn5", StringComparison.OrdinalIgnoreCase))
                   .OrderByDescending(path => new FileInfo(path).Length)
                   .FirstOrDefault()
               ?? throw new FileNotFoundException($"Car has no visual KN5 model: {model}", conventional);
    }

    internal readonly record struct GridPlacement(RaceGridPose Pose, bool LayoutFallback, float Snap, bool Corrected);

    internal static List<GridPlacement> GroundCircuitGrid(SortedDictionary<int, Matrix4x4> transforms,
        RaceRouteSurfaceResult surface, IReadOnlyList<Kn5Triangle> layout, out string? limit)
    {
        var grid = new List<GridPlacement>();
        limit = null;
        foreach (var (index, matrix) in transforms)
        {
            if (grid.Count == 254) break; // Maximum grid size in race-physics.bin.
            if (index != grid.Count)
            {
                limit = $"Missing AC_START_{grid.Count}.";
                break;
            }
            try
            {
                var start = RaceGridPose.FromMatrix(matrix);
                var candidate = FindGridPose(start, surface.GridGroundingTriangles, layout,
                    out bool fallback, out float snap, surface.ProjectedRoute);
                RaceGridPose pose;
                if (!surface.UsesSplineRibbon)
                    pose = candidate ?? throw MissingGridSurface(start);
                else if (candidate is null || !TryMatchLaunchDeck(start, candidate.Value, surface.ProjectedRoute, out pose))
                {
                    if (!TryRaiseToBridge(start, surface, layout, out pose))
                    {
                        if (candidate is null) throw MissingGridSurface(start);
                        limit = $"AC_START_{index} does not match the height or direction of the selected road.";
                        break;
                    }
                    fallback = false;
                    snap = 0;
                }
                // Two distinct markers can collapse onto the same road edge during grounding.
                int conflict = grid.FindIndex(other => Vector3.DistanceSquared(other.Pose.Position, pose.Position)
                    < MinimumGridSeparationMeters * MinimumGridSeparationMeters);
                if (conflict >= 0)
                {
                    limit = $"AC_START_{index} is too close to AC_START_{conflict}.";
                    break;
                }
                bool tilted = Vector3.Transform(Vector3.UnitY, pose.Orientation).Y < 0.5f;
                if (tilted && !TryStraightenGridPose(pose, surface.ProjectedRoute, out pose))
                {
                    limit = $"AC_START_{index} is tilted and cannot be aligned with the nearby AI line.";
                    break;
                }
                float drop = start.Position.Y - pose.Position.Y;
                grid.Add(new GridPlacement(pose, fallback, snap, tilted || drop > MaximumRouteGridDropMeters || drop < -0.1f));
            }
            catch (InvalidDataException ex)
            {
                limit = $"AC_START_{index} • {ex.Message}.";
                break;
            }
        }
        return grid;
    }

    internal static List<Kn5Triangle> CheckLaunchFootprints(List<RaceGridPose> grid,
        List<Kn5Triangle> road, IReadOnlyList<RaceRoutePoint> route,
        IReadOnlyList<Kn5Triangle> layout, ref string? limit)
    {
        // Keep only an unbroken prefix. Rebuild after a cut so an excluded slot cannot
        // contribute unrelated geometry to the final collider.
        while (grid.Count >= 2)
        {
            var unsupported = grid.Where(pose => !HasGridLaunchSupport(pose, road)).ToArray();
            if (unsupported.Length == 0) return road;
            var augmented = DeduplicateTriangles(road.Concat(unsupported.SelectMany(
                pose => BuildGridLaunchSupportTriangles(pose, route, layout))));
            int failed = grid.FindIndex(pose => !HasGridLaunchSupport(pose, augmented));
            if (failed < 0) return augmented;
            limit = $"AC_START_{failed} has no continuous launch surface.";
            grid.RemoveRange(failed, grid.Count - failed);
        }

        throw new InvalidDataException($"{limit ?? "Fewer than two AC_START positions."} "
                                       + "A bot race requires at least two consecutive usable grid positions.");
    }

    internal static RaceGridPose GroundGridPose(RaceGridPose pose, IReadOnlyList<Kn5Triangle> triangles)
    {
        if (TryGroundGridPose(pose, triangles, MaximumRouteGridDropMeters, out var grounded))
            return grounded;
        throw new InvalidDataException($"AC grid position {pose.Position} has no physical track surface below it");
    }

    internal static RaceGridPose GroundGridPose(RaceGridPose pose,
        IReadOnlyList<Kn5Triangle> routeTriangles,
        IReadOnlyList<Kn5Triangle> layoutTriangles, out bool usedLayoutFallback)
        => GroundGridPose(pose, routeTriangles, layoutTriangles, out usedLayoutFallback, out _);

    internal static RaceGridPose GroundGridPose(RaceGridPose pose,
        IReadOnlyList<Kn5Triangle> routeTriangles,
        IReadOnlyList<Kn5Triangle> layoutTriangles, out bool usedLayoutFallback,
        out float snapDistance, IReadOnlyList<RaceRoutePoint>? projectedRoute = null)
        => FindGridPose(pose, routeTriangles, layoutTriangles, out usedLayoutFallback, out snapDistance,
            projectedRoute) ?? throw MissingGridSurface(pose);

    private static InvalidDataException MissingGridSurface(RaceGridPose pose) =>
        new($"AC grid position {pose.Position} has no physical track surface below it in the selected route or layout");

    private static RaceGridPose? FindGridPose(RaceGridPose pose, IReadOnlyList<Kn5Triangle> routeTriangles,
        IReadOnlyList<Kn5Triangle> layoutTriangles, out bool usedLayoutFallback,
        out float snapDistance, IReadOnlyList<RaceRoutePoint>? projectedRoute)
    {
        if (TryGroundGridPose(pose, routeTriangles, MaximumRouteGridDropMeters, out var grounded))
        {
            usedLayoutFallback = false;
            snapDistance = 0;
            return grounded;
        }

        // Some tracks place the whole grid at one elevation above a sloping straight,
        // or bury markers slightly under the asphalt. Prefer a verified vertical hit
        // to moving the car sideways. Never extend the raw layout or lateral limits.
        if (projectedRoute is not null
            && TryFindSurfaceHeight(pose.Position, pose.Position.Y, routeTriangles,
                MaximumVerifiedGridDropMeters, out float roadY)
            && roadY <= pose.Position.Y + MaximumBuriedGridDepthMeters
            && FindGridRoad(pose.Position with { Y = roadY }, projectedRoute) >= 0
            && (!TryFindSurfaceHeight(pose.Position, pose.Position.Y, layoutTriangles,
                    MaximumVerifiedGridDropMeters, out float nearestY)
                || Math.Abs(nearestY - roadY) <= 0.1f))
        {
            usedLayoutFallback = false;
            snapDistance = 0;
            return pose with { Position = pose.Position with { Y = roadY } };
        }

        if (TrySnapAndGroundGridPose(pose, routeTriangles, MaximumRouteGridDropMeters,
                MaximumRouteGridSnapMeters, out grounded, out snapDistance))
        {
            usedLayoutFallback = false;
            return grounded;
        }

        // AC_START transforms normally sit roughly one metre above the road. Keep this fallback
        // deliberately tighter than route grounding so a missing upper deck cannot silently snap
        // a multilevel grid to unrelated geometry below it.
        if (TryGroundGridPose(pose, layoutTriangles, 1.5f, out grounded))
        {
            usedLayoutFallback = true;
            snapDistance = 0;
            return grounded;
        }

        if (TrySnapAndGroundGridPose(pose, layoutTriangles, maximumDropMeters: 1.5f,
                MaximumLayoutGridSnapMeters, out grounded, out snapDistance))
        {
            usedLayoutFallback = true;
            return grounded;
        }

        usedLayoutFallback = false;
        snapDistance = 0;
        return null;
    }

    // A start marker can sit between a ramp and the road below (Battersea Bridge).
    // Only lift in place when exactly one racing surface crosses this X/Z and a
    // physical road independently confirms its height. Reject markers already on asphalt.
    private static bool TryRaiseToBridge(RaceGridPose start, RaceRouteSurfaceResult surface,
        IReadOnlyList<Kn5Triangle> layout, out RaceGridPose raised)
    {
        raised = start;
        var p = start.Position;
        float? deck = null;
        foreach (var triangle in surface.Triangles)
        {
            if (!TryGetSurfaceHeight(triangle, p.X, p.Z, out float y)) continue;
            if (deck.HasValue && Math.Abs(deck.Value - y) > 0.1f) return false;
            deck ??= y;
        }
        if (deck is null
            || !TryFindSurfaceHeight(p, deck.Value, surface.GridGroundingTriangles, 0.1f, out float roadY)
            || roadY - p.Y <= MaximumBuriedGridDepthMeters || roadY - p.Y > MaximumBridgeGridLiftMeters
            || TryFindSurfaceHeight(p, p.Y, layout, MaximumBuriedGridDepthMeters, out _))
            return false;

        var pose = start with { Position = p with { Y = roadY } };
        return TryMatchLaunchDeck(start, pose, surface.ProjectedRoute, out raised, MathF.Cos(MathF.PI / 9));
    }

    private static bool TryMatchLaunchDeck(RaceGridPose start, RaceGridPose pose, IReadOnlyList<RaceRoutePoint> route,
        out RaceGridPose aligned, float minimumAlignment = 0.5f)
    {
        aligned = pose;
        int index = Enumerable.Range(0, route.Count).MinBy(i => Vector3.DistanceSquared(pose.Position, route[i].Position));
        var point = route[index];
        float error = Math.Abs(Vector3.Dot(pose.Position - point.Position, point.SurfaceNormal));
        var forward = Vector3.Transform(Vector3.UnitZ, pose.Orientation) with { Y = 0 };
        if (!(error <= GridLaunchSupportVerticalMarginMeters * point.SurfaceNormal.Y
              && Vector3.Dot(forward, GridRoadDirection(route, index)) > minimumAlignment))
            return false;
        // A buried marker can also carry the pitch of the road below. Keep its
        // horizontal heading but rest the car on the ramp before releasing it.
        if (pose.Position.Y > start.Position.Y + 0.1f && point.SurfaceNormal.Y >= 0.5f
            && Vector3.Transform(Vector3.UnitY, pose.Orientation).Y >= 0.5f)
        {
            forward.Y = -Vector3.Dot(forward, point.SurfaceNormal) / point.SurfaceNormal.Y;
            aligned = pose with { Orientation = RacePhysicsMath.FromForwardUp(forward, point.SurfaceNormal) };
        }
        return true;
    }

    private static Vector3 GridRoadDirection(IReadOnlyList<RaceRoutePoint> route, int index)
    {
        var tangent = route[Math.Min(index + 1, route.Count - 1)].Position - route[Math.Max(index - 1, 0)].Position;
        return Vector3.Normalize(tangent with { Y = 0 });
    }

    // Some exporters roll the start axes by 90 or 180 degrees. Keep the authored
    // heading only when it agrees with the nearby road's direction within 20 degrees.
    private static bool TryStraightenGridPose(RaceGridPose pose, IReadOnlyList<RaceRoutePoint> route,
        out RaceGridPose upright)
    {
        upright = pose;
        // At least the inner edge of the grounded car must reach the route corridor.
        int index = FindGridRoad(pose.Position, route, GridLaunchSampleHalfWidthMeters);
        if (index < 0) return false;
        var forward = Vector3.Transform(Vector3.UnitZ, pose.Orientation) with { Y = 0 };
        if (!(Vector3.Dot(forward, GridRoadDirection(route, index)) >= MathF.Cos(MathF.PI / 9))) return false;
        upright = pose with { Orientation = Quaternion.CreateFromAxisAngle(Vector3.UnitY, MathF.Atan2(forward.X, forward.Z)) };
        return true;
    }

    // Test the plane of the projected AI line at the exact hit. A staggered grid can
    // straddle the outermost cell of the rasterized route filter. Never infer a deck
    // from X/Z alone when another branch crosses the same corridor.
    private static int FindGridRoad(Vector3 hit, IReadOnlyList<RaceRoutePoint> route, float halfWidth = 0)
    {
        int match = -1;
        float nearestMatch = float.PositiveInfinity;
        float nearestOtherDeck = float.PositiveInfinity;
        for (int i = 0; i < route.Count; i++)
        {
            var point = route[i];
            float distance = HorizontalDistanceSquared(point.Position, hit);
            float width = Math.Min(MaximumGridLaunchSupportHalfWidthMeters,
                Math.Max(point.SideLeft, point.SideRight) + GridLaunchSupportLateralMarginMeters + halfWidth);
            if (distance > width * width || point.SurfaceNormal.Y < 0.5f) continue;
            float heightError = Math.Abs(Vector3.Dot(hit - point.Position, point.SurfaceNormal)
                                         / point.SurfaceNormal.Y);
            if (heightError <= 0.5f && distance < nearestMatch)
            {
                match = i;
                nearestMatch = distance;
            }
            else if (heightError > GridLaunchSupportVerticalMarginMeters)
                nearestOtherDeck = Math.Min(nearestOtherDeck, distance);
        }
        return MathF.Sqrt(nearestOtherDeck) > MathF.Sqrt(nearestMatch) + 1.5f ? match : -1;
    }

    private static bool TryGroundGridPose(RaceGridPose pose, IReadOnlyList<Kn5Triangle> triangles,
        float maximumDropMeters, out RaceGridPose grounded)
    {
        float surfaceY = float.NegativeInfinity;
        foreach (var triangle in triangles)
        {
            if (!TryGetSurfaceHeight(triangle, pose.Position.X, pose.Position.Z, out float candidateY))
                continue;
            if (candidateY <= pose.Position.Y + 0.1f && candidateY >= pose.Position.Y - maximumDropMeters)
                surfaceY = Math.Max(surfaceY, candidateY);
        }

        if (!float.IsFinite(surfaceY))
        {
            grounded = default;
            return false;
        }
        grounded = pose with { Position = pose.Position with { Y = surfaceY } };
        return true;
    }

    private static bool TrySnapAndGroundGridPose(RaceGridPose pose,
        IReadOnlyList<Kn5Triangle> triangles, float maximumDropMeters,
        float maximumSnapMeters, out RaceGridPose grounded, out float snapDistance)
    {
        Vector2 point = new(pose.Position.X, pose.Position.Z);
        float maximumDistanceSquared = maximumSnapMeters * maximumSnapMeters;
        float bestDistanceSquared = float.PositiveInfinity;
        float bestVerticalDifference = float.PositiveInfinity;
        Vector3 best = default;
        foreach (var triangle in triangles)
        {
            if (!RaceRouteSurfaceBuilder.IsUsableSurface(triangle))
                continue;
            Vector2 candidate = ClosestPointOnTriangleBoundary(point,
                new Vector2(triangle.A.X, triangle.A.Z),
                new Vector2(triangle.B.X, triangle.B.Z),
                new Vector2(triangle.C.X, triangle.C.Z));
            float distanceSquared = Vector2.DistanceSquared(point, candidate);
            if (distanceSquared > maximumDistanceSquared
                || !TryGetSurfaceHeight(triangle, candidate.X, candidate.Y, out float candidateY)
                || candidateY > pose.Position.Y + 0.1f
                || candidateY < pose.Position.Y - maximumDropMeters)
                continue;

            float verticalDifference = Math.Abs(candidateY - pose.Position.Y);
            if (distanceSquared > bestDistanceSquared + 1e-4f
                || Math.Abs(distanceSquared - bestDistanceSquared) <= 1e-4f
                && verticalDifference >= bestVerticalDifference)
                continue;
            bestDistanceSquared = distanceSquared;
            bestVerticalDifference = verticalDifference;
            best = new Vector3(candidate.X, candidateY, candidate.Y);
        }

        if (!float.IsFinite(bestDistanceSquared))
        {
            grounded = default;
            snapDistance = 0;
            return false;
        }

        grounded = pose with { Position = best };
        snapDistance = MathF.Sqrt(bestDistanceSquared);
        return true;
    }

    private static Vector2 ClosestPointOnTriangleBoundary(Vector2 point,
        Vector2 a, Vector2 b, Vector2 c)
    {
        Vector2 ab = ClosestPointOnSegment(point, a, b);
        Vector2 bc = ClosestPointOnSegment(point, b, c);
        Vector2 ca = ClosestPointOnSegment(point, c, a);
        float abDistance = Vector2.DistanceSquared(point, ab);
        float bcDistance = Vector2.DistanceSquared(point, bc);
        float caDistance = Vector2.DistanceSquared(point, ca);
        return abDistance <= bcDistance && abDistance <= caDistance
            ? ab
            : bcDistance <= caDistance ? bc : ca;
    }

    private static Vector2 ClosestPointOnSegment(Vector2 point, Vector2 from, Vector2 to)
    {
        Vector2 segment = to - from;
        float lengthSquared = segment.LengthSquared();
        float progress = lengthSquared <= 1e-8f
            ? 0
            : Math.Clamp(Vector2.Dot(point - from, segment) / lengthSquared, 0, 1);
        return from + segment * progress;
    }

    internal static IReadOnlyList<Kn5Triangle> BuildGridLaunchSupportTriangles(
        RaceGridPose pose, IReadOnlyList<RaceRoutePoint> route,
        IReadOnlyList<Kn5Triangle> layoutTriangles)
    {
        var forward = Vector3.Transform(Vector3.UnitZ, pose.Orientation) with { Y = 0 };
        if (forward.LengthSquared() < 1e-6f)
            forward = Vector3.UnitZ;
        else
            forward = Vector3.Normalize(forward);
        var from = pose.Position - forward * GridLaunchSupportBehindMeters;
        var to = pose.Position + forward * GridLaunchSupportAheadMeters;

        float nearestRouteDistance = route.Count == 0
            ? MinimumGridLaunchSupportHalfWidthMeters
            : MathF.Sqrt(route.Min(point => HorizontalDistanceSquared(point.Position, pose.Position)));
        float halfWidth = Math.Clamp(nearestRouteDistance + GridLaunchSupportLateralMarginMeters,
            MinimumGridLaunchSupportHalfWidthMeters, MaximumGridLaunchSupportHalfWidthMeters);

        float minimumY = pose.Position.Y;
        float maximumY = pose.Position.Y;
        float routeBandHalfWidth = halfWidth + GridLaunchSupportLateralMarginMeters;
        foreach (var point in route)
        {
            if (HorizontalDistanceSquaredToSegment(point.Position, from, to)
                > routeBandHalfWidth * routeBandHalfWidth)
                continue;
            minimumY = Math.Min(minimumY, point.Position.Y);
            maximumY = Math.Max(maximumY, point.Position.Y);
        }
        minimumY -= GridLaunchSupportVerticalMarginMeters;
        maximumY += GridLaunchSupportVerticalMarginMeters;

        var result = new List<Kn5Triangle>();
        foreach (var triangle in layoutTriangles)
        {
            float triangleMinimumY = Math.Min(triangle.A.Y, Math.Min(triangle.B.Y, triangle.C.Y));
            float triangleMaximumY = Math.Max(triangle.A.Y, Math.Max(triangle.B.Y, triangle.C.Y));
            if (triangleMaximumY < minimumY || triangleMinimumY > maximumY
                || !RaceRouteSurfaceBuilder.IsUsableSurface(triangle)
                || !TriangleTouchesHorizontalCorridor(triangle, from, to, halfWidth))
                continue;
            result.Add(triangle);
        }
        return result;
    }

    internal static bool HasGridLaunchSupport(RaceGridPose pose,
        IReadOnlyList<Kn5Triangle> finalTriangles)
    {
        var forward = Vector3.Transform(Vector3.UnitZ, pose.Orientation) with { Y = 0 };
        if (forward.LengthSquared() < 1e-6f)
            forward = Vector3.UnitZ;
        else
            forward = Vector3.Normalize(forward);
        var right = Vector3.Normalize(Vector3.Cross(Vector3.UnitY, forward));
        float[] longitudinalSamples = [-1.5f, 0, 1.5f, 5, 10, 15, 20, 25];
        float[] lateralSamples = [-GridLaunchSampleHalfWidthMeters, 0, GridLaunchSampleHalfWidthMeters];
        foreach (float lateral in lateralSamples)
        {
            float referenceY = pose.Position.Y;
            float previousDistance = 0, grade = 0;
            foreach (float longitudinal in longitudinalSamples)
            {
                var sample = pose.Position + forward * longitudinal + right * lateral;
                float step = longitudinal - previousDistance;
                // Where a ramp splits from another road, follow the grade of the
                // previous samples. Keep the height limit relative to the last hit.
                if (!TryFindSurfaceHeight(sample, referenceY, finalTriangles,
                        maximumHeightDifferenceMeters: 1.5f, out float nextY, grade * step))
                    return false;
                grade = (nextY - referenceY) / step;
                previousDistance = longitudinal;
                referenceY = nextY;
            }
        }
        return true;
    }

    private static bool TryFindSurfaceHeight(Vector3 point, float referenceY,
        IReadOnlyList<Kn5Triangle> triangles, float maximumHeightDifferenceMeters,
        out float surfaceY, float expectedRise = 0)
    {
        surfaceY = 0;
        float bestDifference = float.PositiveInfinity;
        foreach (var triangle in triangles)
        {
            if (!TryGetSurfaceHeight(triangle, point.X, point.Z, out float candidateY))
                continue;
            float rise = candidateY - referenceY;
            float difference = Math.Abs(rise - expectedRise);
            if (Math.Abs(rise) > maximumHeightDifferenceMeters || difference >= bestDifference)
                continue;
            bestDifference = difference;
            surfaceY = candidateY;
        }
        return float.IsFinite(bestDifference);
    }

    private static bool TriangleTouchesHorizontalCorridor(Kn5Triangle triangle,
        Vector3 from, Vector3 to, float halfWidth)
    {
        Span<Vector3> samples = stackalloc Vector3[7]
        {
            triangle.A,
            triangle.B,
            triangle.C,
            (triangle.A + triangle.B) * 0.5f,
            (triangle.B + triangle.C) * 0.5f,
            (triangle.C + triangle.A) * 0.5f,
            (triangle.A + triangle.B + triangle.C) / 3f
        };
        float maximumDistanceSquared = halfWidth * halfWidth;
        foreach (var sample in samples)
        {
            if (HorizontalDistanceSquaredToSegment(sample, from, to) <= maximumDistanceSquared)
                return true;
        }
        return false;
    }

    private static float HorizontalDistanceSquared(Vector3 first, Vector3 second)
    {
        float x = first.X - second.X;
        float z = first.Z - second.Z;
        return x * x + z * z;
    }

    private static float HorizontalDistanceSquaredToSegment(Vector3 point,
        Vector3 from, Vector3 to)
    {
        var segment = (to - from) with { Y = 0 };
        var relative = (point - from) with { Y = 0 };
        float lengthSquared = segment.LengthSquared();
        float progress = lengthSquared <= 1e-6f
            ? 0
            : Math.Clamp(Vector3.Dot(relative, segment) / lengthSquared, 0, 1);
        var closest = from + segment * progress;
        return HorizontalDistanceSquared(point, closest);
    }

    private static bool TryGetSurfaceHeight(Kn5Triangle triangle, float x, float z, out float height)
    {
        float normalY = Vector3.Cross(triangle.B - triangle.A, triangle.C - triangle.A).Y;
        if (Math.Abs(normalY) <= 1e-6f)
        {
            height = 0;
            return false;
        }

        float denominator = (triangle.B.Z - triangle.C.Z) * (triangle.A.X - triangle.C.X)
                            + (triangle.C.X - triangle.B.X) * (triangle.A.Z - triangle.C.Z);
        if (Math.Abs(denominator) < 1e-8f)
        {
            height = 0;
            return false;
        }

        float a = ((triangle.B.Z - triangle.C.Z) * (x - triangle.C.X)
                   + (triangle.C.X - triangle.B.X) * (z - triangle.C.Z)) / denominator;
        float b = ((triangle.C.Z - triangle.A.Z) * (x - triangle.C.X)
                   + (triangle.A.X - triangle.C.X) * (z - triangle.C.Z)) / denominator;
        float c = 1 - a - b;
        const float edgeTolerance = -1e-4f;
        if (a < edgeTolerance || b < edgeTolerance || c < edgeTolerance)
        {
            height = 0;
            return false;
        }

        height = a * triangle.A.Y + b * triangle.B.Y + c * triangle.C.Y;
        return true;
    }

    internal static RaceWheelCollider[] ReadWheelColliders(
        IReadOnlyList<Kn5NamedTransform> transforms, string model,
        RaceCarPhysicsCalibration calibration = default)
    {
        string[] wheelNames = ["WHEEL_LF", "WHEEL_RF", "WHEEL_LR", "WHEEL_RR"];
        var wheels = new RaceWheelCollider[wheelNames.Length];
        for (int i = 0; i < wheelNames.Length; i++)
        {
            string name = wheelNames[i];
            var matches = transforms.Where(node => node.Name.Equals(name, StringComparison.OrdinalIgnoreCase)).ToArray();
            if (matches.Length != 1)
                throw new InvalidDataException($"Car {model} must expose exactly one {name} transform; found {matches.Length}");

            var visualCenter = matches[0].Transform.Translation;
            float radius = calibration.IsAuthoritative
                ? i < 2 ? calibration.FrontTyreRadius : calibration.RearTyreRadius
                : visualCenter.Y;
            if (!float.IsFinite(radius) || radius is < 0.1f or > 1.5f)
                throw new InvalidDataException($"Car {model} has an invalid {name} wheel radius/height: {radius}");
            // The KN5 wheel node is a visual transform and is not a reliable tyre radius. Keep its
            // authored axle position, but ground the physical wheel center using the actual tyre.
            var physicalCenter = visualCenter with { Y = radius };
            wheels[i] = new RaceWheelCollider(physicalCenter, radius);
        }
        return wheels;
    }

    internal static float GetProtocolReferenceHeight(IReadOnlyList<Kn5NamedTransform> transforms,
        string model, RaceCarPhysicsCalibration calibration)
    {
        string[] wheelNames = ["WHEEL_LF", "WHEEL_RF", "WHEEL_LR", "WHEEL_RR"];
        float visualWheelHeight = wheelNames.Select(name => transforms.Single(node =>
                node.Name.Equals(name, StringComparison.OrdinalIgnoreCase)).Transform.Translation.Y)
            .Average();
        // AC applies GRAPHICS_OFFSET to the rendered KN5 client-side. The network reference must
        // compensate for that offset and for visual wheel nodes that are not authored at the real
        // tyre radius, otherwise some cars render deeply buried while their physical wheels are
        // correctly grounded.
        float referenceHeight = calibration.IsAuthoritative
            ? GetProtocolReferenceHeight(
                (calibration.FrontTyreRadius + calibration.RearTyreRadius) * 0.5f,
                visualWheelHeight, calibration.GraphicsOffset.Y)
            : visualWheelHeight;
        if (!float.IsFinite(referenceHeight) || referenceHeight is < 0.05f or > 2f)
            throw new InvalidDataException($"Car {model} has an invalid visual/protocol reference height: {referenceHeight}");
        return referenceHeight;
    }

    internal static float GetProtocolReferenceHeight(float tyreRadius, float visualWheelHeight,
        float graphicsOffsetY)
    {
        const float visualTyreClearanceMeters = 0.02f;
        return tyreRadius - visualWheelHeight - graphicsOffsetY + visualTyreClearanceMeters;
    }
}

internal readonly record struct RacePhysicsBuildResult(int GridSlots, int TrackTriangles, int CarColliders,
    IReadOnlyList<string> IncludedTrackMeshes, int SourceDriveTriangles, int RouteDriveTriangles,
    double RouteCoverage, bool UsesSplineRibbon, int SourceBarrierTriangles, int RouteBarrierTriangles,
    int LayoutGridGroundingFallbacks, int SnappedGridPositions, float MaximumGridSnapDistance,
    int GridLaunchSupportTriangles, bool UsesPitExitGrid,
    IReadOnlyList<RaceCarCalibrationBuildResult> CarCalibrations, string? GridLimit, int CorrectedGridPositions);

internal readonly record struct RaceCarCalibrationBuildResult(string Model, float FrontTyreRadius,
    float RearTyreRadius, float ProtocolReferenceHeight, Vector3 GraphicsOffset, string Source);
