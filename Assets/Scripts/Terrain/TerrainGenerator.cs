using UnityEngine;
using System.Collections.Generic;
using System.Linq;

/// <summary>
/// Valheim-style procedural terrain generator:
/// - Seeded world with deterministic chunk + biome placement
/// - Biome "capitals" that claim territory via warped Voronoi influence
/// - Distance-from-center bands (spawn meadows → outer biomes)
/// - Elevation-aware biome fallback
/// - Chunk streaming around the player
/// </summary>
public class TerrainGenerator : MonoBehaviour
{
    [Header("Terrain Settings")]
    [SerializeField] private int chunkSize = 50;
    [SerializeField] private float worldRadius = 2000f;
    [SerializeField] private float noiseScale = 50f;
    [SerializeField] private float heightScale = 20f;
    [SerializeField] private AnimationCurve heightCurve = AnimationCurve.EaseInOut(0, 0, 1, 1);

    [Header("World Seed")]
    [Tooltip("Primary world seed. Same seed = same world layout.")]
    [SerializeField] private int worldSeed = 12345;
    [Tooltip("Optional string seed. If set, overrides worldSeed via a stable hash.")]
    [SerializeField] private string seedString = "";
    [SerializeField] private bool useSeedString = false;

    [Header("Elevation Materials")]
    [SerializeField] private Material grassMaterial;
    [SerializeField] private Material dirtMaterial;
    [SerializeField] private Material rockMaterial;
    [SerializeField] private Material snowMaterial;

    [Header("Material Height Thresholds")]
    [SerializeField] private float grassHeight = 0f;
    [SerializeField] private float dirtHeight = 5f;
    [SerializeField] private float rockHeight = 10f;
    [SerializeField] private float snowHeight = 17f;

    [Header("Material Tiling")]
    [SerializeField] private float uvScale = 2f;

    [Header("Biome Settings")]
    [SerializeField] private Biome[] biomes;
    [Tooltip("Approximate spacing between biome capitals in world units. Larger = bigger biome blobs.")]
    [SerializeField] private float capitalSpacing = 180f;
    [Tooltip("How far capitals may jitter from their grid cell (0-0.5 of spacing).")]
    [Range(0f, 0.5f)]
    [SerializeField] private float capitalJitter = 0.35f;
    [Tooltip("Warps chunk lookups so biome borders feel organic instead of circular.")]
    [SerializeField] private float borderWarpScale = 90f;
    [SerializeField] private float borderWarpStrength = 28f;
    [Tooltip("Radius around world center forced to the spawn biome.")]
    [SerializeField] private float spawnBiomeRadius = 220f;

    [Header("Chunk Loading")]
    [SerializeField] private Transform playerTransform;
    [SerializeField] private float chunkLoadDistance = 200f;
    [SerializeField] private float chunkUnloadDistance = 300f;

    [Header("Performance")]
    [SerializeField] private int maxObjectsPerChunk = 100;
    [SerializeField] private float objectSpacing = 2f;
    [Tooltip("Base chance to attempt object spawning at each candidate cell.")]
    [Range(0f, 1f)]
    [SerializeField] private float objectAttemptChance = 0.12f;

    [Header("Debug")]
    [SerializeField] private bool showDebugLogs = true;
    [SerializeField] private bool colorByBiome = true;
    [SerializeField] private bool showObjectSpawnPoints = false;

    private readonly Dictionary<Vector2Int, TerrainChunk> activeChunks = new Dictionary<Vector2Int, TerrainChunk>();
    private readonly Dictionary<Vector2Int, Biome> biomeChunkMap = new Dictionary<Vector2Int, Biome>();
    private readonly List<BiomeCapital> biomeCapitals = new List<BiomeCapital>();

    private Vector2Int lastPlayerChunk = new Vector2Int(int.MinValue, int.MinValue);
    private GameObject chunksContainer;
    private int totalChunksGenerated;
    private int groundLayerId = -1;
    private int resolvedSeed;
    private Biome spawnBiome;

    /// <summary>
    /// Origin point where a biome starts claiming territory.
    /// </summary>
    private class BiomeCapital
    {
        public Vector2 worldPosition;
        public Vector2Int chunkCoordinate;
        public Biome biome;
        public float influence;
        public float claimRadius;

        public BiomeCapital(Vector2 worldPos, Vector2Int chunkCoord, Biome biome, float influence, float claimRadius)
        {
            worldPosition = worldPos;
            chunkCoordinate = chunkCoord;
            this.biome = biome;
            this.influence = influence;
            this.claimRadius = claimRadius;
        }
    }

    private void Start()
    {
        resolvedSeed = ResolveSeed();
        groundLayerId = LayerMask.NameToLayer("Ground");
        if (groundLayerId == -1)
        {
            Debug.LogWarning("[TerrainGenerator] 'Ground' layer not found. Using Default layer. Create a 'Ground' layer in Tags and Layers.");
            groundLayerId = 0;
        }

        if (playerTransform == null)
        {
            GameObject player = GameObject.FindGameObjectWithTag("Player");
            playerTransform = player != null ? player.transform : null;
            if (playerTransform == null)
                Debug.LogError("[TerrainGenerator] Player not found. Assign playerTransform or tag a GameObject as 'Player'.");
        }

        chunksContainer = new GameObject("Terrain_Chunks");
        chunksContainer.transform.SetParent(transform, false);

        EnsureDefaultMaterials();
        spawnBiome = FindSpawnBiome();
        GenerateBiomeCapitals();

        if (showDebugLogs)
        {
            Debug.Log(
                $"[TerrainGenerator] Seed={resolvedSeed} | Capitals={biomeCapitals.Count} | Biomes={biomes?.Length ?? 0} | WorldRadius={worldRadius}",
                gameObject);
        }

        if (playerTransform != null)
            UpdateChunks();
    }

    private void Update()
    {
        if (playerTransform == null)
            return;

        Vector2Int playerChunk = GetChunkCoordinates(playerTransform.position);
        if (playerChunk == lastPlayerChunk)
            return;

        lastPlayerChunk = playerChunk;
        UpdateChunks();

        if (showDebugLogs)
            Debug.Log($"[TerrainGenerator] Player chunk {playerChunk}. Active chunks: {activeChunks.Count}", gameObject);
    }

    #region Seed + Biome Capitals

    private int ResolveSeed()
    {
        if (useSeedString && !string.IsNullOrWhiteSpace(seedString))
            return HashSeedString(seedString);

        return worldSeed;
    }

    /// <summary>
    /// Stable non-cryptographic string hash so the same seed string always maps to the same int.
    /// </summary>
    public static int HashSeedString(string value)
    {
        unchecked
        {
            int hash = 216613626;
            for (int i = 0; i < value.Length; i++)
            {
                hash ^= value[i];
                hash *= 16777619;
            }

            // Avoid 0 which can make some RNG sequences feel degenerate.
            return hash == 0 ? 1 : hash;
        }
    }

    private Biome FindSpawnBiome()
    {
        if (biomes == null || biomes.Length == 0)
            return null;

        Biome marked = biomes.FirstOrDefault(b => b != null && b.isSpawnBiome);
        return marked != null ? marked : biomes[0];
    }

    /// <summary>
    /// Places biome capitals on a jittered seed grid, preferring biomes whose
    /// distance-from-center band matches Valheim-style world rings.
    /// </summary>
    private void GenerateBiomeCapitals()
    {
        biomeCapitals.Clear();
        biomeChunkMap.Clear();

        if (biomes == null || biomes.Length == 0)
        {
            Debug.LogError("[TerrainGenerator] No biomes configured.");
            return;
        }

        System.Random capitalRandom = new System.Random(MixSeed(resolvedSeed, 0xC0FFEE));
        float spacing = Mathf.Max(40f, capitalSpacing);
        int gridRadius = Mathf.CeilToInt(worldRadius / spacing) + 1;

        // Guaranteed spawn capital at world center.
        if (spawnBiome != null)
        {
            biomeCapitals.Add(new BiomeCapital(
                Vector2.zero,
                Vector2Int.zero,
                spawnBiome,
                Mathf.Clamp01(spawnBiome.spreadChance + 0.25f),
                Mathf.Max(spawnBiomeRadius, spacing * 0.9f)
            ));
        }

        for (int gx = -gridRadius; gx <= gridRadius; gx++)
        {
            for (int gz = -gridRadius; gz <= gridRadius; gz++)
            {
                if (gx == 0 && gz == 0)
                    continue;

                float cellX = gx * spacing;
                float cellZ = gz * spacing;

                float jitterX = ((float)capitalRandom.NextDouble() * 2f - 1f) * spacing * capitalJitter;
                float jitterZ = ((float)capitalRandom.NextDouble() * 2f - 1f) * spacing * capitalJitter;

                Vector2 worldPos = new Vector2(cellX + jitterX, cellZ + jitterZ);
                float distanceFromCenter = worldPos.magnitude;

                if (distanceFromCenter > worldRadius)
                    continue;

                // Skip cells that would fight the protected spawn meadows.
                if (distanceFromCenter < spawnBiomeRadius * 0.75f)
                    continue;

                float normalizedDistance = Mathf.Clamp01(distanceFromCenter / Mathf.Max(1f, worldRadius));
                Biome biome = SelectBiomeForDistance(normalizedDistance, capitalRandom);
                if (biome == null)
                    continue;

                float influence = Mathf.Clamp01(biome.spreadChance);
                float claimRadius = spacing * Mathf.Lerp(0.85f, 1.45f, influence);

                Vector2Int chunkCoord = new Vector2Int(
                    Mathf.FloorToInt(worldPos.x / chunkSize),
                    Mathf.FloorToInt(worldPos.y / chunkSize)
                );

                biomeCapitals.Add(new BiomeCapital(worldPos, chunkCoord, biome, influence, claimRadius));

                if (showDebugLogs)
                {
                    Debug.Log(
                        $"[Biome Capital] {biome.biomeName} at {worldPos} (dist={distanceFromCenter:F0}, band={normalizedDistance:F2})",
                        gameObject);
                }
            }
        }
    }

    /// <summary>
    /// Picks a biome valid for this normalized world-ring, weighted by spawnChance.
    /// </summary>
    private Biome SelectBiomeForDistance(float normalizedDistance, System.Random random)
    {
        List<Biome> candidates = new List<Biome>();
        List<float> weights = new List<float>();
        float totalWeight = 0f;

        foreach (Biome biome in biomes)
        {
            if (biome == null)
                continue;

            if (normalizedDistance < biome.minDistanceFromCenter || normalizedDistance > biome.maxDistanceFromCenter)
                continue;

            // Spawn biomes should dominate only near center; de-weight them outward.
            float weight = Mathf.Max(0.01f, biome.spawnChance);
            if (biome.isSpawnBiome && normalizedDistance > 0.15f)
                weight *= 0.15f;

            candidates.Add(biome);
            weights.Add(weight);
            totalWeight += weight;
        }

        if (candidates.Count == 0)
        {
            // Soft fallback: nearest band match by center distance.
            Biome best = null;
            float bestScore = float.MaxValue;
            foreach (Biome biome in biomes)
            {
                if (biome == null)
                    continue;

                float mid = (biome.minDistanceFromCenter + biome.maxDistanceFromCenter) * 0.5f;
                float score = Mathf.Abs(mid - normalizedDistance);
                if (score < bestScore)
                {
                    bestScore = score;
                    best = biome;
                }
            }

            return best ?? biomes[0];
        }

        float roll = (float)random.NextDouble() * totalWeight;
        float accumulated = 0f;
        for (int i = 0; i < candidates.Count; i++)
        {
            accumulated += weights[i];
            if (roll <= accumulated)
                return candidates[i];
        }

        return candidates[candidates.Count - 1];
    }

    /// <summary>
    /// Valheim-like claim: warp the sample point, then choose the strongest nearby capital.
    /// Result is cached so chunk biome assignment stays persistent for the session.
    /// </summary>
    private Biome GetBiomeForChunk(Vector2Int chunkCoord)
    {
        if (biomeChunkMap.TryGetValue(chunkCoord, out Biome cached))
            return cached;

        if (biomes == null || biomes.Length == 0)
            return null;

        Vector2 chunkCenter = new Vector2(
            (chunkCoord.x + 0.5f) * chunkSize,
            (chunkCoord.y + 0.5f) * chunkSize
        );

        float distanceFromCenter = chunkCenter.magnitude;
        if (spawnBiome != null && distanceFromCenter <= spawnBiomeRadius)
        {
            biomeChunkMap[chunkCoord] = spawnBiome;
            return spawnBiome;
        }

        // Domain warp so borders are irregular instead of perfect circles around capitals.
        float warpX = (GetSeededPerlin(chunkCenter.x, chunkCenter.y, borderWarpScale, 11.3f) - 0.5f) * 2f * borderWarpStrength;
        float warpZ = (GetSeededPerlin(chunkCenter.x, chunkCenter.y, borderWarpScale, 47.8f) - 0.5f) * 2f * borderWarpStrength;
        Vector2 sample = chunkCenter + new Vector2(warpX, warpZ);

        BiomeCapital bestCapital = null;
        float bestScore = float.MaxValue;

        foreach (BiomeCapital capital in biomeCapitals)
        {
            float distance = Vector2.Distance(sample, capital.worldPosition);

            // Stronger influence / larger claim radius = easier to win nearby chunks.
            float softness = Mathf.Lerp(1.15f, 0.55f, capital.influence);
            float score = distance * softness / Mathf.Max(0.01f, capital.claimRadius);

            // Tiny seeded bias prevents perfectly tied borders from flickering.
            float bias = GetSeededPerlin(capital.worldPosition.x, capital.worldPosition.y, 64f, chunkCoord.x * 0.37f + chunkCoord.y * 0.19f);
            score += bias * 0.05f;

            if (score < bestScore)
            {
                bestScore = score;
                bestCapital = capital;
            }
        }

        Biome selected = bestCapital != null ? bestCapital.biome : spawnBiome ?? biomes[0];

        // Elevation gate: if the winning biome cannot exist here, find a valid replacement.
        float elevation = SampleElevation(chunkCenter.x, chunkCenter.y);
        if (selected != null && (elevation < selected.minElevation || elevation > selected.maxElevation))
        {
            Biome replacement = FindBiomeForElevation(elevation, distanceFromCenter / Mathf.Max(1f, worldRadius));
            if (replacement != null)
                selected = replacement;
        }

        biomeChunkMap[chunkCoord] = selected;
        return selected;
    }

    private Biome FindBiomeForElevation(float elevation, float normalizedDistance)
    {
        Biome best = null;
        float bestScore = float.MaxValue;

        foreach (Biome biome in biomes)
        {
            if (biome == null)
                continue;

            if (elevation < biome.minElevation || elevation > biome.maxElevation)
                continue;

            float mid = (biome.minDistanceFromCenter + biome.maxDistanceFromCenter) * 0.5f;
            float score = Mathf.Abs(mid - normalizedDistance) - biome.spawnChance;
            if (score < bestScore)
            {
                bestScore = score;
                best = biome;
            }
        }

        return best;
    }

    #endregion

    #region Chunk Streaming + Generation

    private void UpdateChunks()
    {
        Vector2Int playerChunk = GetChunkCoordinates(playerTransform.position);
        HashSet<Vector2Int> chunksToLoad = new HashSet<Vector2Int>();

        int chunkLoadRadius = Mathf.CeilToInt(chunkLoadDistance / chunkSize);
        for (int x = -chunkLoadRadius; x <= chunkLoadRadius; x++)
        {
            for (int z = -chunkLoadRadius; z <= chunkLoadRadius; z++)
            {
                Vector2Int chunkCoord = playerChunk + new Vector2Int(x, z);
                float distance = Vector2Int.Distance(playerChunk, chunkCoord) * chunkSize;
                if (distance <= chunkLoadDistance)
                    chunksToLoad.Add(chunkCoord);
            }
        }

        List<Vector2Int> chunksToUnload = new List<Vector2Int>();
        foreach (Vector2Int chunkCoord in activeChunks.Keys)
        {
            float distance = Vector2Int.Distance(playerChunk, chunkCoord) * chunkSize;
            if (distance > chunkUnloadDistance)
                chunksToUnload.Add(chunkCoord);
        }

        foreach (Vector2Int chunkCoord in chunksToUnload)
        {
            if (showDebugLogs)
                Debug.Log($"[TerrainGenerator] Unload chunk {chunkCoord}", gameObject);

            Destroy(activeChunks[chunkCoord].gameObject);
            activeChunks.Remove(chunkCoord);
        }

        foreach (Vector2Int chunkCoord in chunksToLoad)
        {
            if (!activeChunks.ContainsKey(chunkCoord))
                GenerateChunk(chunkCoord);
        }
    }

    private void GenerateChunk(Vector2Int chunkCoord)
    {
        GameObject chunkObject = new GameObject($"Chunk_{chunkCoord.x}_{chunkCoord.y}");
        chunkObject.transform.SetParent(chunksContainer.transform, false);
        chunkObject.transform.position = new Vector3(chunkCoord.x * chunkSize, 0f, chunkCoord.y * chunkSize);

        TerrainChunk chunk = chunkObject.AddComponent<TerrainChunk>();
        chunk.Initialize(chunkCoord, chunkSize, worldRadius);

        Biome biome = GetBiomeForChunk(chunkCoord);
        chunk.SetBiome(biome);

        GenerateElevatedGroundMesh(chunkObject, chunkCoord, biome);
        SpawnObjectsInChunk(chunkObject, chunkCoord, biome);

        activeChunks[chunkCoord] = chunk;
        totalChunksGenerated++;

        if (showDebugLogs)
            Debug.Log($"[TerrainGenerator] Generated chunk {chunkCoord} ({biome?.biomeName ?? "None"})", gameObject);
    }

    private void GenerateElevatedGroundMesh(GameObject chunkObject, Vector2Int chunkCoord, Biome biome)
    {
        GameObject groundObject = new GameObject("Ground");
        groundObject.transform.SetParent(chunkObject.transform, false);
        groundObject.transform.localPosition = Vector3.zero;
        groundObject.tag = "Ground";
        groundObject.layer = groundLayerId;

        MeshFilter meshFilter = groundObject.AddComponent<MeshFilter>();
        MeshRenderer meshRenderer = groundObject.AddComponent<MeshRenderer>();

        Mesh groundMesh = new Mesh();
        groundMesh.name = $"Ground_Chunk_{chunkCoord.x}_{chunkCoord.y}";

        int vertsPerSide = chunkSize + 1;
        Vector3[] vertices = new Vector3[vertsPerSide * vertsPerSide];
        Color[] vertexColors = new Color[vertices.Length];
        Vector2[] uv = new Vector2[vertices.Length];

        int vertexIndex = 0;
        for (int z = 0; z <= chunkSize; z++)
        {
            for (int x = 0; x <= chunkSize; x++)
            {
                float worldX = chunkCoord.x * chunkSize + x;
                float worldZ = chunkCoord.y * chunkSize + z;
                float elevation = SampleElevation(worldX, worldZ);

                vertices[vertexIndex] = new Vector3(x, elevation, z);
                vertexColors[vertexIndex] = colorByBiome && biome != null
                    ? biome.biomeColor
                    : GetMaterialColorForHeight(elevation);
                uv[vertexIndex] = new Vector2((x / (float)chunkSize) * uvScale, (z / (float)chunkSize) * uvScale);
                vertexIndex++;
            }
        }

        int[] triangles = new int[chunkSize * chunkSize * 6];
        int triangleIndex = 0;
        for (int z = 0; z < chunkSize; z++)
        {
            for (int x = 0; x < chunkSize; x++)
            {
                int topLeft = z * vertsPerSide + x;
                int topRight = topLeft + 1;
                int bottomLeft = (z + 1) * vertsPerSide + x;
                int bottomRight = bottomLeft + 1;

                triangles[triangleIndex++] = topLeft;
                triangles[triangleIndex++] = bottomLeft;
                triangles[triangleIndex++] = topRight;
                triangles[triangleIndex++] = topRight;
                triangles[triangleIndex++] = bottomLeft;
                triangles[triangleIndex++] = bottomRight;
            }
        }

        groundMesh.vertices = vertices;
        groundMesh.triangles = triangles;
        groundMesh.uv = uv;
        groundMesh.colors = vertexColors;
        groundMesh.RecalculateNormals();
        groundMesh.RecalculateBounds();
        meshFilter.sharedMesh = groundMesh;

        if (biome != null && biome.biomeMaterial != null)
            meshRenderer.sharedMaterial = biome.biomeMaterial;
        else
            meshRenderer.material = GetMaterialForHeight(heightScale * 0.5f);

        MeshCollider collider = groundObject.AddComponent<MeshCollider>();
        collider.sharedMesh = groundMesh;
    }

    private void SpawnObjectsInChunk(GameObject chunkObject, Vector2Int chunkCoord, Biome biome)
    {
        if (biome?.objects == null || biome.objects.Length == 0)
            return;

        System.Random chunkRandom = CreateChunkRandom(chunkCoord);
        int spawned = 0;

        // Stride candidate cells so spacing + maxObjectsPerChunk actually matter.
        int stride = Mathf.Max(1, Mathf.RoundToInt(Mathf.Max(objectSpacing, 1f)));

        for (int x = 0; x < chunkSize && spawned < maxObjectsPerChunk; x += stride)
        {
            for (int z = 0; z < chunkSize && spawned < maxObjectsPerChunk; z += stride)
            {
                if (chunkRandom.NextDouble() > objectAttemptChance)
                    continue;

                float worldX = chunkCoord.x * chunkSize + x + (float)chunkRandom.NextDouble() * stride;
                float worldZ = chunkCoord.y * chunkSize + z + (float)chunkRandom.NextDouble() * stride;
                float elevation = SampleElevation(worldX, worldZ);
                Vector3 position = new Vector3(worldX, elevation, worldZ);

                if (SpawnBiomeObjects(position, biome, chunkObject.transform, chunkRandom))
                    spawned++;
            }
        }
    }

    private bool SpawnBiomeObjects(Vector3 position, Biome biome, Transform parent, System.Random chunkRandom)
    {
        bool spawnedAny = false;

        foreach (BiomeObject biomeObject in biome.objects)
        {
            if (biomeObject?.prefab == null)
                continue;

            if (chunkRandom.NextDouble() > biomeObject.spawnChance)
                continue;

            float scatter = Mathf.Max(0.1f, biomeObject.minimumDistance > 0f ? biomeObject.minimumDistance : objectSpacing);
            Vector3 spawnPos = position + new Vector3(
                ((float)chunkRandom.NextDouble() * 2f - 1f) * scatter * 0.35f,
                0f,
                ((float)chunkRandom.NextDouble() * 2f - 1f) * scatter * 0.35f
            );

            GameObject instance = Instantiate(biomeObject.prefab, spawnPos, Quaternion.identity, parent);
            PositionObjectOnTerrain(instance, position.y, biomeObject.yOffset);

            if (!Mathf.Approximately(biomeObject.minXRotation, biomeObject.maxXRotation) || biomeObject.minXRotation != 0f)
            {
                float xRot = Mathf.Lerp(biomeObject.minXRotation, biomeObject.maxXRotation, (float)chunkRandom.NextDouble());
                instance.transform.Rotate(xRot, 0f, 0f, Space.Self);
            }

            if (!Mathf.Approximately(biomeObject.minYRotation, biomeObject.maxYRotation) || biomeObject.minYRotation != 0f)
            {
                float yRot = Mathf.Lerp(biomeObject.minYRotation, biomeObject.maxYRotation, (float)chunkRandom.NextDouble());
                instance.transform.Rotate(0f, yRot, 0f, Space.Self);
            }

            instance.name = $"{biomeObject.prefab.name}_{chunkRandom.Next(0, 100000)}";
            spawnedAny = true;

            if (showObjectSpawnPoints)
                Debug.DrawLine(position, position + Vector3.up * 0.5f, Color.green, 5f);
        }

        return spawnedAny;
    }

    private void PositionObjectOnTerrain(GameObject objectInstance, float terrainElevation, float yOffset = 0f)
    {
        Collider[] colliders = objectInstance.GetComponentsInChildren<Collider>();
        if (colliders.Length > 0)
        {
            Bounds bounds = colliders[0].bounds;
            for (int i = 1; i < colliders.Length; i++)
                bounds.Encapsulate(colliders[i].bounds);

            SetY(objectInstance, terrainElevation + bounds.extents.y + yOffset);
            return;
        }

        Renderer[] renderers = objectInstance.GetComponentsInChildren<Renderer>();
        if (renderers.Length > 0)
        {
            Bounds bounds = renderers[0].bounds;
            for (int i = 1; i < renderers.Length; i++)
                bounds.Encapsulate(renderers[i].bounds);

            SetY(objectInstance, terrainElevation + bounds.extents.y + yOffset);
            return;
        }

        SetY(objectInstance, terrainElevation + yOffset);
    }

    private static void SetY(GameObject go, float y)
    {
        Vector3 p = go.transform.position;
        p.y = y;
        go.transform.position = p;
    }

    #endregion

    #region Noise / Materials / Helpers

    private float SampleElevation(float worldX, float worldZ)
    {
        float heightNoise = GetSeededPerlin(worldX * 0.5f, worldZ * 0.5f, noiseScale * 2f, 0f);
        return heightCurve.Evaluate(heightNoise) * heightScale;
    }

    /// <summary>
    /// Perlin sample offset by the world seed so different seeds produce different terrain/biomes.
    /// </summary>
    private float GetSeededPerlin(float x, float z, float scale, float channelOffset)
    {
        float safeScale = Mathf.Max(0.0001f, scale);
        float seedOffsetX = (resolvedSeed % 100000) * 0.137f + channelOffset * 17.13f;
        float seedOffsetZ = (resolvedSeed % 100000) * 0.311f + channelOffset * 9.71f;
        return Mathf.PerlinNoise((x + seedOffsetX) / safeScale, (z + seedOffsetZ) / safeScale);
    }

    private System.Random CreateChunkRandom(Vector2Int chunkCoord)
    {
        int chunkSeed = MixSeed(resolvedSeed, chunkCoord.x);
        chunkSeed = MixSeed(chunkSeed, chunkCoord.y);
        chunkSeed = MixSeed(chunkSeed, 0x2F81A3);
        return new System.Random(chunkSeed);
    }

    private static int MixSeed(int seed, int value)
    {
        unchecked
        {
            int h = seed;
            h ^= value * -862048943;
            h = (h << 13) | (h >> 19);
            h *= 5 + -2048144789;
            h ^= h >> 16;
            return h == 0 ? 1 : h;
        }
    }

    private Material GetMaterialForHeight(float height)
    {
        if (height < grassHeight)
            return grassMaterial;
        if (height < dirtHeight)
            return dirtMaterial;
        if (height < rockHeight)
            return rockMaterial;
        return snowMaterial;
    }

    private Color GetMaterialColorForHeight(float height)
    {
        if (height < grassHeight)
            return new Color(0.2f, 0.8f, 0.2f);
        if (height < dirtHeight)
            return new Color(0.6f, 0.4f, 0.2f);
        if (height < rockHeight)
            return new Color(0.5f, 0.5f, 0.5f);
        return new Color(0.9f, 0.9f, 0.95f);
    }

    private Vector2Int GetChunkCoordinates(Vector3 position)
    {
        return new Vector2Int(
            Mathf.FloorToInt(position.x / chunkSize),
            Mathf.FloorToInt(position.z / chunkSize)
        );
    }

    private void EnsureDefaultMaterials()
    {
        if (grassMaterial == null)
            grassMaterial = CreateDefaultMaterial(new Color(0.2f, 0.8f, 0.2f), "Grass");
        if (dirtMaterial == null)
            dirtMaterial = CreateDefaultMaterial(new Color(0.6f, 0.4f, 0.2f), "Dirt");
        if (rockMaterial == null)
            rockMaterial = CreateDefaultMaterial(new Color(0.5f, 0.5f, 0.5f), "Rock");
        if (snowMaterial == null)
            snowMaterial = CreateDefaultMaterial(new Color(0.9f, 0.9f, 0.95f), "Snow");
    }

    private Material CreateDefaultMaterial(Color color, string name)
    {
        Shader shader = Shader.Find("Standard");
        if (shader == null)
            shader = Shader.Find("Universal Render Pipeline/Lit");
        if (shader == null)
            shader = Shader.Find("Sprites/Default");

        Material mat = new Material(shader);
        mat.color = color;
        mat.name = name;
        return mat;
    }

    public int GetActiveChunkCount() => activeChunks.Count;
    public int GetTotalChunksGenerated() => totalChunksGenerated;
    public int GetResolvedSeed() => resolvedSeed;
    public Biome GetBiomeAtWorldPosition(Vector3 worldPosition) => GetBiomeForChunk(GetChunkCoordinates(worldPosition));

    #endregion
}

public class TerrainChunk : MonoBehaviour
{
    private Vector2Int chunkCoord;
    private int chunkSize;
    private float worldRadius;
    private Biome biome;

    public void Initialize(Vector2Int coord, int size, float radius)
    {
        chunkCoord = coord;
        chunkSize = size;
        worldRadius = radius;
    }

    public void SetBiome(Biome biomeData) => biome = biomeData;
    public Biome GetBiome() => biome;
    public Vector2Int GetCoordinates() => chunkCoord;
}

[System.Serializable]
public class Biome
{
    [Header("Biome Info")]
    public string biomeName = "Meadows";
    [TextArea(1, 2)]
    public string biomeDescription = "Open grasslands near spawn";

    [Header("World Ring (Valheim-style)")]
    [Tooltip("Mark one biome as the protected spawn biome near world center.")]
    public bool isSpawnBiome = false;

    [Range(0f, 1f)]
    [Tooltip("Normalized min distance from world center (0 = center, 1 = world edge).")]
    public float minDistanceFromCenter = 0f;

    [Range(0f, 1f)]
    [Tooltip("Normalized max distance from world center (0 = center, 1 = world edge).")]
    public float maxDistanceFromCenter = 1f;

    [Header("Biome Spawning")]
    [Range(0f, 1f)]
    [Tooltip("Relative weight when choosing among valid biomes for a capital.")]
    public float spawnChance = 0.5f;

    [Range(0f, 1f)]
    [Tooltip("How aggressively this capital claims neighboring chunks.")]
    public float spreadChance = 0.7f;

    [Header("Elevation Range")]
    public float minElevation = 0f;
    public float maxElevation = 100f;

    [Header("Biome Material")]
    public Material biomeMaterial;

    [Header("Objects")]
    public BiomeObject[] objects;

    [Header("Visual")]
    public Color biomeColor = Color.green;
}

[System.Serializable]
public class BiomeObject
{
    [Header("Object")]
    public GameObject prefab;

    [Range(0f, 1f)]
    public float spawnChance = 0.1f;

    [Tooltip("Preferred spacing from other candidate spawn cells.")]
    public float minimumDistance = 1f;

    [Header("Position Adjustment")]
    public float yOffset = 0f;

    [Header("X-Axis Rotation")]
    public float minXRotation = 0f;
    public float maxXRotation = 0f;

    [Header("Y-Axis Rotation")]
    public float minYRotation = 0f;
    public float maxYRotation = 0f;
}
