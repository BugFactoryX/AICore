namespace AICore.Tests.Catalog;

internal sealed class SyntheticClothingIndex(string indexName) : HttpMessageHandler
{
    public const string ClusterName = "aicore-cluster";
    public const string ClusterUuid = "abcdefghijklmnopqrstuv";
    private const string IndexUuid = "synthetic-index";
    private static readonly JsonSerializerOptions Wire = new(JsonSerializerDefaults.Web);

    public Dictionary<string, JsonElement> Documents { get; } = new(StringComparer.Ordinal);
    public List<(HttpMethod Method, string Path)> Requests { get; } = [];
    public string ReturnedClusterUuid { get; set; } = ClusterUuid;
    public string? ReturnedIndexName { get; set; }
    public bool GrantSeedRights { get; set; } = true;
    public bool AllowLocalSeed { get; set; }
    public int LocalNodeCount { get; set; } = 1;
    public int? DenyLocalSeedFromProbe { get; set; }
    private int _nodeProbes;
    public bool CompleteCount { get; set; } = true;
    public bool AcknowledgeIndex { get; set; } = true;
    public int? FailAfterCreates { get; set; }
    public ClothingProduct? ConcurrentLegacyProduct { get; set; }
    public long? SequenceNumber { get; set; }
    public JsonElement? Mapping { get; set; }
    public Func<JsonElement, object>? SearchReply { get; set; }

    public ElasticsearchClient CreateClient()
    {
        var invoker = new HttpRequestInvoker((original, _) =>
        {
            original.Dispose();
            return this;
        });
        var settings = new ElasticsearchClientSettings(new SingleNodePool(new Uri("https://127.0.0.1:9201")), invoker).MaximumRetries(0);
        return new ElasticsearchClient(settings);
    }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var path = request.RequestUri?.AbsolutePath ?? throw new InvalidOperationException("Missing request path.");
        Requests.Add((request.Method, path));
        var method = request.Method;
        if (path == "/" && method == HttpMethod.Get)
        {
            return Json(HttpStatusCode.OK, new { name = "synthetic-node", cluster_name = ClusterName, cluster_uuid = ReturnedClusterUuid });
        }

        if (path == "/_nodes" && method == HttpMethod.Get)
        {
            _nodeProbes++;
            var allowed = AllowLocalSeed && (DenyLocalSeedFromProbe is null || _nodeProbes < DenyLocalSeedFromProbe);
            return Json(HttpStatusCode.OK, new
            {
                _nodes = new { total = LocalNodeCount, successful = LocalNodeCount, failed = 0 },
                nodes = new { local = new { attributes = new { aicore_legacy_seed = allowed ? "enabled" : "disabled" } } }
            });
        }

        if (path == "/_security/user/_has_privileges" && method == HttpMethod.Post)
        {
            return Json(HttpStatusCode.OK, new { username = "synthetic-key", has_all_requested = GrantSeedRights });
        }

        var indexPath = $"/{indexName}";
        var content = request.Content is null ? string.Empty : await ReadContentAsync(request.Content, cancellationToken);
        if (path == indexPath)
        {
            return IndexResponse(method, content);
        }

        if (path == $"{indexPath}/_mapping" && method == HttpMethod.Get)
        {
            return IndexResponse(method, content);
        }

        if (path == $"{indexPath}/_count" && method == HttpMethod.Get)
        {
            return Json(HttpStatusCode.OK, new { count = Documents.Count, _shards = Shards(CompleteCount) });
        }

        if (path == $"{indexPath}/_stats/docs" && method == HttpMethod.Get)
        {
            var sequence = SequenceNumber ?? Documents.Count - 1;
            return Json(HttpStatusCode.OK, new
            {
                _shards = Shards(complete: true),
                indices = new Dictionary<string, object>
                {
                    [indexName] = new
                    {
                        uuid = IndexUuid,
                        shards = new Dictionary<string, object>
                        {
                            ["0"] = new[] { new { routing = new { primary = true }, seq_no = new { max_seq_no = sequence, global_checkpoint = sequence } } }
                        }
                    }
                }
            });
        }

        if (path == $"{indexPath}/_bulk" && method == HttpMethod.Post)
        {
            return BulkResponse(content);
        }

        if (path == $"{indexPath}/_mget" && method == HttpMethod.Post)
        {
            using var body = JsonDocument.Parse(content);
            var docs = body.RootElement.GetProperty("ids").EnumerateArray().Select(id => GetDocument(id.GetString()!)).ToArray();
            return Json(HttpStatusCode.OK, new { docs });
        }

        var getPrefix = $"{indexPath}/_doc/";
        if (path.StartsWith(getPrefix, StringComparison.Ordinal) && method == HttpMethod.Get)
        {
            var id = path[getPrefix.Length..];
            return Json(Documents.ContainsKey(id) ? HttpStatusCode.OK : HttpStatusCode.NotFound, GetDocument(id));
        }

        if (path == $"{indexPath}/_search" && method == HttpMethod.Post)
        {
            return SearchResponse(content);
        }

        return Json(HttpStatusCode.NotImplemented, new { error = "The synthetic transport does not implement this operation." });
    }

    private HttpResponseMessage IndexResponse(HttpMethod method, string content)
    {
        if (method == HttpMethod.Head)
        {
            return Json(Mapping.HasValue ? HttpStatusCode.OK : HttpStatusCode.NotFound, new { });
        }

        if (method == HttpMethod.Put)
        {
            if (Mapping.HasValue)
            {
                return Json(HttpStatusCode.BadRequest, new { error = new { type = "resource_already_exists_exception" }, status = 400 });
            }

            using var body = JsonDocument.Parse(content);
            Mapping = body.RootElement.GetProperty("mappings").Clone();
            return Json(HttpStatusCode.OK, new { acknowledged = AcknowledgeIndex, shards_acknowledged = AcknowledgeIndex, index = indexName });
        }

        return Json(HttpStatusCode.OK, new Dictionary<string, object>
        {
            [ReturnedIndexName ?? indexName] = new
            {
                aliases = new { },
                mappings = Mapping,
                settings = new { index = new { uuid = IndexUuid, final_pipeline = "_none" } }
            }
        });
    }

    private static async Task<string> ReadContentAsync(HttpContent content, CancellationToken cancellationToken)
    {
        if (!content.Headers.ContentEncoding.Contains("gzip", StringComparer.OrdinalIgnoreCase))
        {
            return await content.ReadAsStringAsync(cancellationToken);
        }

        await using var compressed = await content.ReadAsStreamAsync(cancellationToken);
        await using var decompressed = new GZipStream(compressed, CompressionMode.Decompress);
        using var reader = new StreamReader(decompressed, Encoding.UTF8);
        return await reader.ReadToEndAsync(cancellationToken);
    }

    private HttpResponseMessage BulkResponse(string content)
    {
        if (ConcurrentLegacyProduct is { } product)
        {
            Documents.Add(product.ProductId, JsonSerializer.SerializeToElement(product, Wire));
        }

        var lines = content.Split('\n', StringSplitOptions.RemoveEmptyEntries);
        var items = new List<object>(lines.Length / 2);
        var errors = false;
        for (var line = 0; line < lines.Length; line += 2)
        {
            using var action = JsonDocument.Parse(lines[line]);
            using var document = JsonDocument.Parse(lines[line + 1]);
            var operation = action.RootElement.GetProperty("create");
            var id = operation.GetProperty("_id").GetString() ?? throw new InvalidOperationException("Synthetic bulk create requires an ID.");
            var returnedIndex = operation.TryGetProperty("_index", out var requestedIndex) ? requestedIndex.GetString() : indexName;
            if (returnedIndex != indexName || id != document.RootElement.GetProperty("productId").GetString())
            {
                throw new InvalidOperationException("The bulk operation specifies a different document or index.");
            }

            var status = FailAfterCreates == Documents.Count ? HttpStatusCode.BadRequest
                : Documents.TryAdd(id, document.RootElement.Clone()) ? HttpStatusCode.Created : HttpStatusCode.Conflict;
            var error = status switch
            {
                HttpStatusCode.BadRequest => new { type = "document_parsing_exception", reason = "Synthetic rejected document." },
                HttpStatusCode.Conflict => new { type = "version_conflict_engine_exception", reason = "Synthetic duplicate ID." },
                _ => null
            };
            errors |= error is not null;
            items.Add(new { create = new { _index = indexName, _id = id, status = (int)status, error } });
        }

        return Json(HttpStatusCode.OK, new { took = 1, errors, items });
    }

    private HttpResponseMessage SearchResponse(string content)
    {
        using var body = JsonDocument.Parse(content);
        if (SearchReply is { } reply)
        {
            return Json(HttpStatusCode.OK, reply(body.RootElement));
        }

        var query = body.RootElement.GetProperty("query").GetProperty("bool");
        var required = Clauses(query, "filter");
        var preferred = Clauses(query, "should");
        var excluded = Clauses(query, "must_not");
        var products = Documents.Where(pair => required.All(clause => Matches(pair.Value, clause))
            && !excluded.Any(clause => Matches(pair.Value, clause)))
            .OrderByDescending(pair => preferred.Count(clause => Matches(pair.Value, clause)))
            .ThenBy(pair => pair.Key, StringComparer.Ordinal)
            .Take(body.RootElement.GetProperty("size").GetInt32())
            .Select(pair => new { _index = indexName, _id = pair.Key, _source = pair.Value }).ToArray();
        return Json(HttpStatusCode.OK, new { took = 1, timed_out = false, _shards = Shards(complete: true), hits = new { hits = products } });
    }

    private object GetDocument(string id) => Documents.TryGetValue(id, out var document)
        ? new { _index = indexName, _id = id, found = true, _source = document }
        : new { _index = indexName, _id = id, found = false };

    private static JsonElement[] Clauses(JsonElement query, string kind)
    {
        if (!query.TryGetProperty(kind, out var clauses))
        {
            return [];
        }

        return clauses.ValueKind == JsonValueKind.Object ? [clauses] : clauses.EnumerateArray().ToArray();
    }

    private static bool Matches(JsonElement product, JsonElement clause)
    {
        if (clause.TryGetProperty("match_all", out _))
        {
            return true;
        }

        if (clause.TryGetProperty("constant_score", out var score))
        {
            clause = score.GetProperty("filter");
        }

        var term = clause.GetProperty("term").EnumerateObject().Single();
        var value = term.Value.ValueKind == JsonValueKind.String ? term.Value : term.Value.GetProperty("value");
        return product.GetProperty(term.Name).GetString() == value.GetString();
    }

    private static object Shards(bool complete) => new { total = 1, successful = complete ? 1 : 0, failed = complete ? 0 : 1 };

    private static HttpResponseMessage Json(HttpStatusCode status, object payload)
    {
        var response = new HttpResponseMessage(status)
        {
            Content = new StringContent(JsonSerializer.Serialize(payload, Wire), Encoding.UTF8, "application/json")
        };
        response.Headers.Add("X-Elastic-Product", "Elasticsearch");
        return response;
    }
}
