using Game = Terraria.Main;
using Terraria.IO;
using Terraria.Localization;
using Terraria;
using System.Runtime.CompilerServices;
using System.Runtime.Loader;
using System.Text.Json;
using System.Text;
using Microsoft.Xna.Framework;
using ReLogic.Utilities;
using Terraria.GameContent.Biomes.Desert;
using Terraria.WorldBuilding;
using ThreeWorlds.Live;

internal static class Program
{
    static string engine = "";
    static WorkerRequest request = new();
    public static int Main(string[] args)
    {
        try
        {
            Console.OutputEncoding = Encoding.UTF8;
            if (args.Length < 6) throw new ArgumentException("worker <engine> <new-workdir> <width> <height> <seed> <difficulty> [load-only.wld] [--request=path]");
            engine = Path.GetFullPath(args[0]);
            // Reject overrides in the worker search path as well as mismatched engine files.
            foreach (var (name, sha) in new[] {
                ("OTAPI", SeedCatalog.Current.EngineSha256),
                ("OTAPI.Runtime", "E6FFBD75466C506D753766D76147DA2A46CBE046FE41401E6296F4DDD9325FA8")
            })
            {
                string file = Path.Combine(engine, name + ".dll");
                using var dll = File.OpenRead(file);
                if (Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(dll)) != sha)
                    throw new InvalidDataException($"{name}.dll 与官方 OTAPI.Upcoming 3.3.18 清单不一致。");
                var loaded = AssemblyLoadContext.Default.LoadFromAssemblyPath(file);
                if (!string.Equals(loaded.Location, file, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException($"{name} 加载位置不符。");
            }
            string work = Path.GetFullPath(args[1]);
            string? requestFile = args.Skip(6).FirstOrDefault(a => a.StartsWith("--request="))?[10..];
            if (requestFile != null) request = JsonSerializer.Deserialize<WorkerRequest>(File.ReadAllText(requestFile)) ?? throw new InvalidDataException("worker request missing");
            _ = StyleCatalog.Get(request.Style);
            if (Directory.Exists(work) && Directory.EnumerateFileSystemEntries(work).Any())
                throw new IOException("生成工作目录必须为空。");
            Directory.CreateDirectory(work);
            string? loadFile = args.Skip(6).FirstOrDefault(a => !a.StartsWith("--"));
            if (loadFile != null) loadFile = Path.GetFullPath(loadFile);
            Directory.SetCurrentDirectory(work);
            AssemblyLoadContext.Default.Resolving += (_, name) =>
            {
                string candidate = Path.Combine(engine, name.Name + ".dll");
                return File.Exists(candidate) ? AssemblyLoadContext.Default.LoadFromAssemblyPath(candidate) : null;
            };
            if (loadFile != null)
            {
                Directory.CreateDirectory(Path.Combine(work, "Worlds"));
                File.Copy(loadFile, Path.Combine(work, "Worlds", "SeamSource.wld"));
            }
            return Generate(int.Parse(args[2]), int.Parse(args[3]), args[4], int.Parse(args[5]));
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine(ex);
            return 1;
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static int Generate(int width, int height, string seed, int difficulty)
    {
        if (width < 4200 || width > 25200 || height < 1200 || height > 2400 || height % 150 != 0)
            throw new ArgumentException("不支持的世界尺寸。");
        if (difficulty is < 0 or > 3) throw new ArgumentException("难度必须为 0..3。");
        bool loading = File.Exists(Path.GetFullPath("Worlds/SeamSource.wld"));
        void Stage(string message) => File.AppendAllText("worker-stage.log", $"{DateTimeOffset.Now:O} {message}{Environment.NewLine}");
        Stage("official-otapi-offline");
        string path = Path.GetFullPath("Worlds/SeamSource.wld");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        Terraria.Program.SavePath = Directory.GetCurrentDirectory();
        Game.dedServ = true;
        Game.WorldPath = Path.GetDirectoryName(path)!;
        Game.netMode = 2;
        LanguageManager.Instance.SetLanguage(GameCulture.FromCultureName(GameCulture.CultureName.Chinese));
        using var game = new Game();
        Lang.InitializeLegacyLocalization();
        Game.rand = new Terraria.Utilities.UnifiedRandom();
        Game.showSplash = false;
        game.Initialize();
        // OTAPI initializes the default storage for a standard large map.
        Game.tile = ModFramework.DefaultCollection<ITile>.CreateCollection(width, height, "MapStudio");
        WorldGen.lastMaxTilesX = WorldGen.lastMaxTilesY = 0;
        Game.maxTilesX = width;
        Game.maxTilesY = height;
        Game.GameMode = difficulty;
        if (request.WorldName is string n && (string.IsNullOrWhiteSpace(n) || n.Length > 40 || n.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || n is "." or ".."))
            throw new InvalidDataException("世界名无效。");
        Game.worldName = loading ? "SeamSource" : request.WorldName ?? "SeamSource";
        Game.autoGen = !loading;
        Game.AutogenSeedName = seed;
        WorldGen.WorldGenParam_Evil = request.Evil switch { 1 => 0, 2 => 1, _ => -1 };
        if (!loading) Game.autoGenFileLocation = path;
        Game.ActiveWorldFileData = loading ? WorldFile.GetAllMetadata(path, false) : WorldFile.CreateMetadata(Game.worldName, false, difficulty);
        if (Game.ActiveWorldFileData == null) throw new InvalidDataException("世界元数据读取失败。");
        if (request.SeamWidth is < 0 or > 256) throw new InvalidDataException("接缝宽度无效");
        if (!loading && request.SeamWidth > 0)
        {
            // Reserve both seam bands before native path finding. A track can
            // extend far inland and cannot be moved in pieces after generation.
            int margin = request.SeamWidth + 12;
            On.Terraria.GameContent.Generation.TrackGenerator.IsLocationInvalid += (orig, x, y) =>
                x < margin || x >= width - margin || orig(x, y);
        }
        On.Terraria.WorldBuilding.WorldGenerator.HashWorld += _ => NativeWorldHash.Compute();
        // Process-local, order-equivalent explicit DFS. The native recursive cave
        // counter overflowed the thread-pool stack in Buried Chests on an actual
        // ultra-wide mother world. No shared/core assembly is modified.
        if (!request.FloodProbe) On.Terraria.WorldGen.nextCount += (_, x, y, jungle, lavaOk) =>
            NativeFloodCount.Count(x, y, jungle, lavaOk);
        On.Terraria.WorldGen.GenerateWorld += (orig, p, controller) =>
        {
            if (loading) throw new InvalidDataException("原生读图失败，禁止重新生成替代地图。");
            ApplySeedOptions(seed, request.Style, width, height, difficulty);
            return orig(p, controller);
        };
        LiveSampler? sampler = null;
        On.Terraria.WorldBuilding.GenPass.Apply += (orig, pass, p, config) =>
        {
            sampler?.Enter(pass.Name, p);
            orig(pass, p, config);
        };
        // Vanilla scales desert depth by total world width. A 25k-wide mother world
        // would make a >2400-tile-tall hive. Bound that *biome scale*, not world data.
        // This hook is process-local, used only for oversized offline generation.
        On.Terraria.GameContent.Biomes.Desert.DesertDescription.CreateFromPlacement += (orig, origin) =>
        {
            double nativeScale = Game.maxTilesX / 4200d;
            double scale = Math.Min(nativeScale, Game.maxTilesY / 1200d);
            if (scale >= nativeScale) return orig(origin);
            int columns = (int)(80 * scale);
            int rows = (int)((Terraria.WorldGen.genRand.NextDouble() * 0.5 + 1.5) * 170 * scale);
            if (WorldGen.remixWorldGen) rows = (int)(340 * scale);
            var block = DesertDescription.DefaultBlockScale;
            int biomeWidth = (int)(block.X * columns), biomeHeight = (int)(block.Y * rows);
            origin.X -= biomeWidth / 2;
            var surfaceMap = SurfaceMap.FromArea(origin.X - 5, biomeWidth + 10);
            if (DesertDescription.RowHasInvalidTiles(origin.X, surfaceMap.Bottom, biomeWidth)) return DesertDescription.Invalid;
            int surfaceY = (int)(surfaceMap.Average + surfaceMap.Bottom) / 2;
            origin.Y = surfaceY + Terraria.WorldGen.genRand.Next(40, 60);
            int anniversary = Game.tenthAnniversaryWorld ? (int)(20 * scale) : 0;
            Stage($"bounded-desert nativeScale={nativeScale:F3} effectiveScale={scale:F3} hive={biomeWidth}x{biomeHeight}");
            return new DesertDescription
            {
                CombinedArea = new Rectangle(origin.X, surfaceY, biomeWidth, origin.Y + biomeHeight - surfaceY),
                Hive = new Rectangle(origin.X, origin.Y + anniversary, biomeWidth, biomeHeight - anniversary),
                Desert = new Rectangle(origin.X, surfaceY, biomeWidth, origin.Y + biomeHeight / 2 - surfaceY + anniversary),
                BlockScale = block, BlockColumnCount = columns, BlockRowCount = rows, Surface = surfaceMap, IsValid = true
            };
        };
        if (request.FloodProbe) return NativeFloodTests.Run();
        if (request.ProbeOnly)
        {
            ApplySeedOptions(seed, request.Style, width, height, difficulty);
            NativeSeeds.Export();
            if (request.SeedTests) NativeSeeds.Test();
            File.WriteAllText("seed-probe.json", JsonSerializer.Serialize(new {
                request.Style, seed, Game.maxTilesX, Game.maxTilesY, Game.GameMode,
                flags = WorldFileData.seedOptionsInOrder.Select(v => new { v.ServerConfigName, v.Enabled }),
                roundLandmasses = Terraria.WorldGen.SecretSeed.roundLandmasses.Enabled,
                extraLiquid = Terraria.WorldGen.SecretSeed.extraLiquid.Enabled, networkStarted = false
            }, new JsonSerializerOptions { WriteIndented = true }));
            return 0;
        }
        using var live = sampler = new LiveSampler(request);
        Stage("native-generation-or-load-begin");
        // Use the official offline load/generate routine directly. No DedServ,
        // StartServer, plugin loader, server context or listener is started.
        WorldGen.serverLoadWorld().GetAwaiter().GetResult();
        if (WorldGen.loadFailed || WorldFile.LastThrownLoadException != null)
            throw new InvalidDataException("原生世界生成或加载失败。", WorldFile.LastThrownLoadException);
        WorldFile.SaveWorld(resetTime: false, useTemps: false);
        sampler.Finish();
        Stage("offline-world-saved");
        string file = Game.worldPathName;
        if (!string.Equals(Path.GetDirectoryName(Path.GetFullPath(file)), Path.GetFullPath("Worlds"), StringComparison.OrdinalIgnoreCase)
            || !File.Exists(file) || !file.EndsWith(".wld", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("原生地图未写入指定工作目录。");
        using var header = new BinaryReader(File.OpenRead(file));
        int worldVersion = header.ReadInt32();
        if (worldVersion != SeedCatalog.WorldVersion) throw new InvalidDataException($"原生世界版本异常 {worldVersion}。");
        File.WriteAllText("native-result.json", JsonSerializer.Serialize(new
        {
            completed = true, engine = "OTAPI.Upcoming", path = file, loading, engineVersion = SeedCatalog.Current.EngineVersion, worldVersion,
            name = Game.worldName, Game.tenthAnniversaryWorld, worldId = Game.worldID, width = Game.maxTilesX, height = Game.maxTilesY,
            difficulty = Game.GameMode, seed = Game.ActiveWorldFileData.SeedText,
            spawnX = Game.spawnTileX, spawnY = Game.spawnTileY,
            style = request.Style, inputSeed = seed, Game.skyblockWorld, Game.zenithWorld,
            Game.remixWorld, Game.drunkWorld, Game.notTheBeesWorld,
            networkStarted = false, pluginsLoaded = false, pid = Environment.ProcessId,
            generatorPolicy = "native-generation; typed-tile-world-hash; height-bounded-desert; order-equivalent-iterative-nextCount; offline-process-only",
            at = DateTimeOffset.Now
        }, new JsonSerializerOptions { WriteIndented = true }));
        Console.WriteLine("NATIVE_WORLD_SAVED " + file);
        return 0;
    }

    static void ApplySeedOptions(string seed, string style, int width, int height, int difficulty)
    {
        SeedCatalog.ValidateForStyle(style, request.NativeSeeds ?? [], request.SeedTraits ?? []);
        // Let the real native parser handle full copied codes and custom secret tokens.
        bool copied = WorldFileData.TryApplyingCopiedSeed(seed, false, out string processed, out _, out _);
        string plain = copied ? processed : seed;
        string normalized = System.Text.RegularExpressions.Regex.Replace(plain.ToLowerInvariant(), "[^a-z0-9]", "");
        foreach (var option in WorldFileData.seedOptionsInOrder)
            if (option.SpecialSeedNames.Any(s => s == normalized) ||
                (int.TryParse(plain, out int number) && option.SpecialSeedValues.Contains(number))) option.Enabled = true;
        if (Terraria.WorldGen.SecretSeed.CheckInputForSecretSeed(plain, out var secret)) WorldGen.SecretSeed.Enable(secret, false);
        NativeSeeds.Apply(request.NativeSeeds ?? [], request.SeedTraits ?? []);
        switch (style)
        {
            case "skyblock": WorldGenerationOptions.Get<WorldSeedOption_Skyblock>().Enabled = true; break;
            case "zenith": WorldGenerationOptions.Get<WorldSeedOption_Everything>().Enabled = true; break;
            case "worthy": WorldGenerationOptions.Get<WorldSeedOption_ForTheWorthy>().Enabled = true; break;
            case "bees": WorldGenerationOptions.Get<WorldSeedOption_NotTheBees>().Enabled = true; break;
            case "drunk": WorldGenerationOptions.Get<WorldSeedOption_Drunk>().Enabled = true; break;
            case "remix": WorldGenerationOptions.Get<WorldSeedOption_Remix>().Enabled = true; break;
            case "celebration": WorldGenerationOptions.Get<WorldSeedOption_Anniversary>().Enabled = true; break;
            case "dontstarve": WorldGenerationOptions.Get<WorldSeedOption_DontStarve>().Enabled = true; break;
            case "notraps": WorldGenerationOptions.Get<WorldSeedOption_NoTraps>().Enabled = true; break;
            case "archipelago":
                WorldGen.SecretSeed.Enable(Terraria.WorldGen.SecretSeed.roundLandmasses, false);
                WorldGen.SecretSeed.Enable(Terraria.WorldGen.SecretSeed.extraLiquid, false); break;
        }
        // A copied seed embeds a STANDARD size/difficulty; UI geometry remains authoritative.
        Game.maxTilesX = width; Game.maxTilesY = height; Game.GameMode = difficulty;
        Game.ActiveWorldFileData.SetSeed(plain);
        File.WriteAllText("seed-options.json", JsonSerializer.Serialize(new { input = seed, processed = plain, style, copied,
            width, height, difficulty, flags = WorldFileData.seedOptionsInOrder.Select(v => new { v.ServerConfigName, v.Enabled }),
            requestedNativeSeeds = request.NativeSeeds ?? [], requestedSeedTraits = request.SeedTraits ?? [],
            traits = Terraria.WorldGen.SecretSeed.AllSecretSeeds.Select(s => new { id = s.Localization.Split('.').Last(), s.Enabled }),
            roundLandmasses = Terraria.WorldGen.SecretSeed.roundLandmasses.Enabled, extraLiquid = Terraria.WorldGen.SecretSeed.extraLiquid.Enabled },
            new JsonSerializerOptions { WriteIndented = true }));
    }
}
