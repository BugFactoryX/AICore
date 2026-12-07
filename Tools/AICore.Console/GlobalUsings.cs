global using System;
global using System.Globalization;
global using System.IO;
global using System.Net.Http;
global using System.Net.Http.Json;
global using System.Net.WebSockets;
global using System.Text;
global using System.Text.Json;
global using System.Threading;
global using System.Threading.Tasks;

global using Microsoft.AspNetCore.Http.Connections.Client;
global using Microsoft.AspNetCore.SignalR;
global using Microsoft.AspNetCore.SignalR.Client;
global using Microsoft.Extensions.Configuration;
global using Microsoft.Extensions.DependencyInjection;
global using Microsoft.Extensions.Logging;
global using Microsoft.Extensions.Options;
global using Spectre.Console;

global using AICore.Configurations;
global using AICore.Console.Clients;
global using AICore.Console.DependencyInjection;
global using AICore.Console.Menus;
global using AICore.Contracts;
global using AICore.Contracts.Models;
global using AICore.Localization.Constants;
global using AICore.Localization.Resources;
