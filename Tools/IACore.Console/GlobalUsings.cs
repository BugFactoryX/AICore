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

global using Microsoft.AspNetCore.SignalR;
global using Microsoft.AspNetCore.SignalR.Client;
global using Microsoft.Extensions.Configuration;
global using Microsoft.Extensions.DependencyInjection;
global using Microsoft.Extensions.Logging;
global using Microsoft.Extensions.Options;
global using Spectre.Console;

global using IACore.Configurations;
global using IACore.Console.Clients;
global using IACore.Console.DependencyInjection;
global using IACore.Console.Menus;
global using IACore.Contracts;
global using IACore.Contracts.Models;
global using IACore.Localization.Constants;
global using IACore.Localization.Resources;
