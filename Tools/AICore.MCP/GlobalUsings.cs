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
global using Microsoft.Extensions.Options;
global using ModelContextProtocol;
global using ModelContextProtocol.Protocol;
global using ModelContextProtocol.Server;

global using AICore.Benchmark.Contracts.DTOs;
global using AICore.Benchmark.Contracts.DTOs.Execution;
global using AICore.Benchmark.Contracts.DTOs.Results;
global using AICore.Benchmark.Contracts.Exceptions;
global using AICore.Benchmark.DependencyInjection;
global using AICore.Benchmark.Execution;
global using AICore.MCP.Contracts;
global using AICore.MCP.Tools;
