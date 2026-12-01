// Copyright (c) Microsoft. All rights reserved.
// Licensed under the MIT license. See LICENSE file in the project root for full license information.

namespace Microsoft.Azure.Relay.Bridge.Configuration
{
    using McMaster.Extensions.CommandLineUtils;
    using System;
    using System.Collections.Generic;
    using System.IO;
    using System.Net;
    using System.Reflection;
    using McMaster.Extensions.CommandLineUtils.Abstractions;
    using McMaster.Extensions.CommandLineUtils.HelpText;

    public class CommandLineSettings
    {
#if _WINDOWS
        [Option(CommandOptionType.NoValue, LongName = "svcinstall", ShortName = "I", Description = "Install as Windows Service")]
        public bool? ServiceInstall { get; set; }
        [Option(CommandOptionType.NoValue, LongName = "svcuninstall", ShortName = "U", Description = "Uninstall Windows Service")]
        public bool? ServiceUninstall { get; set; }
#endif
        [Option(CommandOptionType.NoValue, LongName = "svc", ShortName = "svc", Description = "Reserved for background service invocation")]
        public bool? ServiceRun { get; set; }
        [Option(CommandOptionType.SingleValue, ShortName = "a", Description = "Keepalive interval in seconds (default 30)")]
        public int? KeepAliveInterval { get; set; }
        [Option(CommandOptionType.SingleValue, ShortName = "b", Description = "Source address of forwarding connections.")]
        public string BindAddress { get; set; }
        [Option(CommandOptionType.SingleValue, ShortName = "e", Description = "Relay endpoint URI")]
        public Uri EndpointUri { get; set; }
        [Option(CommandOptionType.SingleValue, ShortName = "f", Description = "Configuration file")]
        public string ConfigFile { get; set; }
        [Option(CommandOptionType.SingleValue, ShortName = "l", Description = "Log file")]
        public string LogFile { get; set; }
        [Option(CommandOptionType.NoValue, ShortName = "g", Description = "Allows remote hosts to connect to local forwarded ports")]
        public bool? GatewayPorts { get; set; }
        [Option(CommandOptionType.SingleValue, ShortName = "K", Description = "Azure Relay shared access policy name")]
        public string SharedAccessKeyName { get; set; }
        [Option(CommandOptionType.SingleValue, ShortName = "k", Description = "Azure Relay shared access policy key")]
        public string SharedAccessKey { get; set; }
        [Option(CommandOptionType.MultipleValue, ShortName = "L", Description = "Local forwarder [hostname:]port[/port_name]:relay_name")]
        public IEnumerable<string> LocalForward { get; set; }
        [Option(CommandOptionType.MultipleValue, ShortName = "o", Description = "Configuration file option override key:value")]
        public IEnumerable<string> Option { get; set; }
        [Option(CommandOptionType.NoValue, ShortName = "q", Description = "No log output to stdout/stderr")]
        public bool? Quiet { get; set; }
        [Option(CommandOptionType.MultipleValue, ShortName = "R", Description = "Remote forwarder relay_name:[hostname:]port ", ShowInHelpText = false)]
        public IEnumerable<string> RemoteForwardOld { get; set; }
        [Option(CommandOptionType.MultipleValue, ShortName = "T", Description = "Remote forwarder relay_name:[port_name/][hostname:]port ")]
        public IEnumerable<string> RemoteForward { get; set; }
        [Option(CommandOptionType.MultipleValue, ShortName = "H", Description = "Remote HTTP(S) forwarder relay_name:{http|https}/[hostname:]port ")]
        public IEnumerable<string> RemoteHttpForward { get; set; }
        [Option(CommandOptionType.SingleValue, ShortName = "s", Description = "Azure Relay shared access signature token")]
        public string Signature { get; set; }

        [Option(CommandOptionType.SingleValue, ShortName = "x", Description = "Azure Relay connection string (overridden with -S -K -k -e)")]
        public string ConnectionString { get; set; }

        [Option(CommandOptionType.NoValue, ShortName = "v", Description = "Verbose log output")]
        public bool? Verbose { get; set; }


        public static void Run(string[] args, Func<CommandLineSettings, int> callback)
        {
            CommandLineApplication<CommandLineSettings> app = new CommandLineApplication<CommandLineSettings>();
            app.ModelFactory = () => new CommandLineSettings();
            app.Conventions.UseDefaultConventions().SetAppNameFromEntryAssembly();
            try
            {
                app.Parse(args);
            }
            catch (CommandParsingException e) when (QuotesArgumentValue(e.Message, args))
            {
                // The parser quotes the offending value, and that value can be a key, a signature or a connection string.
                throw new CommandParsingException(e.Command, "Unexpected or invalid command line value. The value is not shown.");
            }
            callback(app.Model);
        }

        static bool QuotesArgumentValue(string message, string[] args)
        {
            foreach (var arg in args)
            {
                string value = arg;
                if (arg.StartsWith("--"))
                {
                    // A long option can carry its value inline as --name=value or --name:value. A value typed
                    // without a separator, as in --namevalue, turns the whole token into an unrecognized option,
                    // so a token without an inline value is checked as a whole.
                    int separator = arg.IndexOfAny(new[] { '=', ':' });
                    value = separator >= 0 && separator < arg.Length - 1 ? arg.Substring(separator + 1) : arg;
                }
                else if (arg.StartsWith("-"))
                {
                    // A short option can carry its value inline as -k=value or -k:value. A value typed
                    // without a space, as in -kvalue, turns the whole token into an unrecognized option.
                    value = arg.Substring(Math.Min(2, arg.Length)).TrimStart('=', ':');
                }
                if (!string.IsNullOrEmpty(value) && message.Contains(value))
                {
                    return true;
                }
            }
            return false;
        }
    }
}
