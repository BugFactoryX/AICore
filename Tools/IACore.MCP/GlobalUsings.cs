global using System;
global using System.ComponentModel;
global using System.IO;
global using System.Linq;
global using System.Text.Json;
global using System.Text.Json.Serialization;
global using System.Text.Json.Serialization.Metadata;
global using System.Threading;
global using System.Threading.Tasks;

global using Microsoft.Extensions.DependencyInjection;
global using Microsoft.Extensions.Hosting;
global using Microsoft.Extensions.Logging;
global using ModelContextProtocol;
global using ModelContextProtocol.Protocol;
global using ModelContextProtocol.Server;

global using IACore.Benchmark.Contracts.DTOs;
global using IACore.Benchmark.Contracts.DTOs.Execution;
global using IACore.Benchmark.Contracts.DTOs.Results;
global using IACore.Benchmark.Contracts.Exceptions;
global using IACore.Benchmark.DependencyInjection;
global using IACore.Benchmark.Execution;
global using IACore.MCP.Contracts;
global using IACore.MCP.Tools;
