global using System;
global using System.Collections.Generic;
global using System.IO;
global using System.Linq;
global using System.Net;
global using System.Net.Http;
global using System.Threading;
global using System.Threading.Tasks;

global using Elastic.Clients.Elasticsearch;
global using Elastic.Clients.Elasticsearch.Aggregations;
global using Elastic.Clients.Elasticsearch.Core.Bulk;
global using Elastic.Clients.Elasticsearch.IndexManagement;
global using Elastic.Clients.Elasticsearch.Mapping;
global using Elastic.Clients.Elasticsearch.QueryDsl;
global using Elastic.Transport.Products.Elasticsearch;

global using IACore.Contracts.Models.Extraction;
global using IACore.Modules.Modules.ClothingSearch.Catalog;
