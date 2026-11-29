using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;

/*** 
 * Change log:
 * ------------------
 * Dec 30, 2012 : Merged in user submitted patch (ID: 10344) to support non-English builds. Thanks jenda__. 
 * 
 */
namespace Rapr.Utils
{
    public class PnpUtil : IDriverStore
    {
        private static readonly Regex AddResultRegex = new Regex(@".+: +([0-9]+)[\r\n].+: +([0-9]+)[\r\n ]+", RegexOptions.Compiled | RegexOptions.Singleline);
        private static readonly char[] NameValueDelimiter = new char[] { ':' };

        public DriverStoreType Type => DriverStoreType.Online;

        [System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1065:Do not raise exceptions in unexpected locations", Justification = "False positive.")]
        public string OfflineStoreLocation => throw new NotSupportedException();

        public bool SupportAddInstall => true;

        public bool SupportForceDeletion => true;

        public bool SupportDeviceNameColumn => true;

        public bool SupportExportDriver => DSEFormHelper.IsWin11OrNewer;

        public bool SupportExportAllDrivers => DSEFormHelper.IsWin11OrNewer;

        public enum PnpUtilOption
        {
            Enumerate,
            Delete,
            ForceDelete,
            Add,
            AddInstall,
            Export,
            ExportAll
        };

        public enum ParsingState
        {
            Header,
            PublishedName,
            PkgProvider,
            Class,
            DriverDateVersion,
            Signer,
        };

        #region IDriverStore Members
        public List<DriverStoreEntry> EnumeratePackages()
        {
            List<DriverStoreEntry> driverStoreEntries = new List<DriverStoreEntry>();
            string output = "";

            if (PnpUtilHelper(PnpUtilOption.Enumerate, null, null, ref output, out _))
            {
                // Parse the output
                driverStoreEntries = DSEFormHelper.IsWin11OrNewer
                    ? ParsePnpUtilXmlEnumerateResult(output)
                    : ParsePnpUtilEnumerateResult(output);

                DriverStoreRepository repository = new DriverStoreRepository();

                for (int i = 0; i < driverStoreEntries.Count; i++)
                {
                    DriverStoreEntry driverStoreEntry = driverStoreEntries[i];

                    if (!string.IsNullOrEmpty(driverStoreEntry.DriverPublishedName))
                    {
                        repository.FindInfInfo(
                            driverStoreEntry.DriverPublishedName,
                            out string driverInfName,
                            out string driverFolderLocation,
                            out long driverSize);

                        if (string.IsNullOrEmpty(driverStoreEntry.DriverInfName)
                            || !string.Equals(driverInfName, DriverStoreRepository.UnknownInfName, StringComparison.OrdinalIgnoreCase))
                        {
                            driverStoreEntry.DriverInfName = driverInfName;
                        }

                        driverStoreEntry.DriverFolderLocation = driverFolderLocation;
                        driverStoreEntry.DriverSize = driverSize;

                        if (!string.IsNullOrEmpty(driverStoreEntry.DriverInfName)
                            && !string.IsNullOrEmpty(driverFolderLocation))
                        {
                            driverStoreEntry.WinPEDriver = WinPEInfDetector.DetectFromInfFile(
                                Path.Combine(driverFolderLocation, driverStoreEntry.DriverInfName));
                        }

                        driverStoreEntries[i] = driverStoreEntry;
                    }
                }
            }

            return ConfigManager.FillDeviceInfo(driverStoreEntries);
        }

        public static List<DriverStoreEntry> ParsePnpUtilXmlEnumerateResult(string xmlOutput)
        {
            List<DriverStoreEntry> driverStoreEntries = new List<DriverStoreEntry>();

            if (string.IsNullOrWhiteSpace(xmlOutput))
            {
                return driverStoreEntries;
            }

            try
            {
                XDocument doc = XDocument.Parse(xmlOutput);
                foreach (XElement driver in doc.Descendants("Driver"))
                {
                    string publishedName = (string)driver.Attribute("DriverName");
                    if (string.IsNullOrWhiteSpace(publishedName))
                    {
                        continue;
                    }

                    string driverClass = ((string)driver.Element("ClassName"))?.Trim();
                    string classGuidText = ((string)driver.Element("ClassGuid"))?.Trim();
                    if (!string.IsNullOrEmpty(classGuidText) && Guid.TryParse(classGuidText, out Guid classGuid))
                    {
                        string classDescription = ConfigManager.GetClassProperty<string>(classGuid, DeviceHelper.DEVPKEY_DeviceClass_Name);
                        if (!string.IsNullOrEmpty(classDescription))
                        {
                            driverClass = classDescription;
                        }
                    }

                    DriverStoreEntry entry = new DriverStoreEntry
                    {
                        DriverPublishedName = publishedName.Trim(),
                        DriverInfName = ((string)driver.Element("OriginalName"))?.Trim(),
                        DriverPkgProvider = ((string)driver.Element("ProviderName"))?.Trim(),
                        DriverClass = driverClass,
                        DriverSignerName = ((string)driver.Element("SignerName"))?.Trim(),
                    };

                    string extensionId = ((string)driver.Element("ExtensionId"))?.Trim();
                    if (!string.IsNullOrEmpty(extensionId) && Guid.TryParse(extensionId, out Guid parsedExtensionId))
                    {
                        entry.DriverExtensionId = parsedExtensionId;
                    }

                    entry.SetDriverDateAndVersion((string)driver.Element("DriverVersion"));
                    driverStoreEntries.Add(entry);
                }
            }
            catch (XmlException ex)
            {
                Trace.TraceError($"Failed to parse pnputil XML output: {ex.Message}");
            }

            return driverStoreEntries;
        }

        public static List<DriverStoreEntry> ParsePnpUtilEnumerateResult(string pnpUtilOutput)
        {
            List<DriverStoreEntry> driverStoreEntries = new List<DriverStoreEntry>();

            using (StringReader sr = new StringReader(pnpUtilOutput))
            {
                DriverStoreEntry driverStoreEntry = new DriverStoreEntry();
                string currentLine;
                bool sawKey = false;
                ParsingState state = ParsingState.Header;

                while ((currentLine = sr.ReadLine()) != null)
                {
                    if (state == ParsingState.Header)
                    {
                        // We're expecting a header. Blank line marks the end of the header.
                        if (currentLine.Length == 0)
                        {
                            state = ParsingState.PublishedName;
                        }

                        continue;
                    }
                    else if (currentLine.Length == 0)
                    {
                        // Blank line means the end of an driver entry.
                        if (!string.IsNullOrEmpty(driverStoreEntry.DriverPublishedName))
                        {
                            driverStoreEntries.Add(driverStoreEntry);
                            driverStoreEntry = new DriverStoreEntry();
                        }

                        // The next line should be driver OEM INF name.
                        state = ParsingState.PublishedName;
                        sawKey = false;
                        continue;
                    }
                    else
                    {
                        bool finishProcessCurrentLine = false;
                        string value = null;
                        bool hasKeyValueDelimiter = currentLine.IndexOf(':') != -1;

                        if (hasKeyValueDelimiter)
                        {
                            string[] currentLineDivided = currentLine.Split(NameValueDelimiter, 2);

                            if (currentLineDivided.Length > 1)
                            {
                                value = currentLineDivided[1].Trim();
                            }
                        }
                        else
                        {
                            value = currentLine.Trim();
                        }

                        if (state == ParsingState.PublishedName)
                        {
                            driverStoreEntry.DriverPublishedName = GetDriverPropAndUpdateParsingState(value, hasKeyValueDelimiter, ParsingState.PkgProvider, out finishProcessCurrentLine, ref sawKey, ref state);

                            if (finishProcessCurrentLine)
                            {
                                continue;
                            }
                        }

                        if (state == ParsingState.PkgProvider)
                        {
                            driverStoreEntry.DriverPkgProvider = GetDriverPropAndUpdateParsingState(value, hasKeyValueDelimiter, ParsingState.Class, out finishProcessCurrentLine, ref sawKey, ref state);

                            if (finishProcessCurrentLine)
                            {
                                continue;
                            }
                        }

                        if (state == ParsingState.Class)
                        {
                            driverStoreEntry.DriverClass = GetDriverPropAndUpdateParsingState(value, hasKeyValueDelimiter, ParsingState.DriverDateVersion, out finishProcessCurrentLine, ref sawKey, ref state);

                            if (finishProcessCurrentLine)
                            {
                                continue;
                            }
                        }

                        if (state == ParsingState.DriverDateVersion)
                        {
                            driverStoreEntry.SetDriverDateAndVersion(GetDriverPropAndUpdateParsingState(value, hasKeyValueDelimiter, ParsingState.Signer, out finishProcessCurrentLine, ref sawKey, ref state));

                            if (finishProcessCurrentLine)
                            {
                                continue;
                            }
                        }

                        if (state == ParsingState.Signer)
                        {
                            driverStoreEntry.DriverSignerName = GetDriverPropAndUpdateParsingState(value, hasKeyValueDelimiter, ParsingState.PublishedName, out finishProcessCurrentLine, ref sawKey, ref state);

                            if (finishProcessCurrentLine)
                            {
                                continue;
                            }
                        }
                    }
                }

                if (!string.IsNullOrEmpty(driverStoreEntry.DriverPublishedName))
                {
                    driverStoreEntries.Add(driverStoreEntry);
                }
            }

            return driverStoreEntries;
        }

        private static string GetDriverPropAndUpdateParsingState(string value, bool hasKeyValueDelimiter, ParsingState nextState, out bool finishProcessCurrentLine, ref bool sawKey, ref ParsingState state)
        {
            string entryValue = null;
            finishProcessCurrentLine = true;

            if (!sawKey)
            {
                if (hasKeyValueDelimiter)
                {
                    if (!string.IsNullOrEmpty(value))
                    {
                        // We got a valid value for current driver property.
                        entryValue = value;

                        // Move to next state
                        state = nextState;
                        sawKey = false;
                    }
                    else
                    {
                        // We don't have the driver property value yet, the value may be in the next line.
                        sawKey = true;
                    }
                }
                else
                {
                    // Extra lines we don't care.
                }
            }
            else
            {
                if (hasKeyValueDelimiter)
                {
                    // The driver property we've already saw doesn't have an value, and now we found a new property,
                    // move to next state and let code for that property to handle it.
                    finishProcessCurrentLine = false;
                }
                else
                {
                    // In last line we had driver property key, but didn't have the value. This line is the value.
                    entryValue = value;
                }

                state = nextState;
                sawKey = false;
            }

            return entryValue;
        }

        private const int ErrorSuccessRebootRequired = 3010;
        private const int ErrorNoMoreItems = 259;

        public bool DeleteDriver(DriverStoreEntry driverStoreEntry, bool forceDelete)
        {
            if (driverStoreEntry == null)
            {
                throw new ArgumentNullException(nameof(driverStoreEntry));
            }

            string dummy = "";
            return PnpUtilHelper(
                forceDelete ? PnpUtilOption.ForceDelete : PnpUtilOption.Delete,
                driverStoreEntry.DriverPublishedName,
                null,
                ref dummy,
                out _);
        }

        public AddDriverResult AddDriver(string infFullPath, bool install)
        {
            string dummy = "";
            if (PnpUtilHelper(
                install ? PnpUtilOption.AddInstall : PnpUtilOption.Add,
                infFullPath,
                null,
                ref dummy,
                out int exitCode))
            {
                return AddDriverResult.Added;
            }

            if (DSEFormHelper.IsWin11OrNewer && exitCode == ErrorNoMoreItems)
            {
                return AddDriverResult.Skipped;
            }

            return AddDriverResult.Failed;
        }
        #endregion

        private static string GetAddArguments(string infName, bool install)
        {
            return (install ? "/i /a " : "/a ") + $"\"{Path.GetFileName(infName)}\"";
        }

        private static string QuoteArgumentPath(string path)
        {
            if (path.EndsWith("\\", StringComparison.Ordinal))
            {
                return $"\"{path}\\\"";
            }

            return $"\"{path}\"";
        }

        private static string BuildArguments(PnpUtilOption option, string target, string destinationPath, bool isWin11OrNewer)
        {
            if (isWin11OrNewer)
            {
                switch (option)
                {
                    case PnpUtilOption.Enumerate:
                        return "/enum-drivers /format xml";

                    case PnpUtilOption.Delete:
                        return $"/delete-driver \"{target}\"";

                    case PnpUtilOption.ForceDelete:
                        return $"/delete-driver \"{target}\" /uninstall /force";

                    case PnpUtilOption.Add:
                        return $"/add-driver \"{Path.GetFileName(target)}\"";

                    case PnpUtilOption.AddInstall:
                        return $"/add-driver \"{Path.GetFileName(target)}\" /install";

                    case PnpUtilOption.Export:
                        return $"/export-driver \"{target}\" {QuoteArgumentPath(destinationPath)}";

                    case PnpUtilOption.ExportAll:
                        return $"/export-driver * {QuoteArgumentPath(destinationPath)}";
                }
            }

            switch (option)
            {
                //
                // [jenda_] I also had problems with some arguments starting "-". "/" works fine
                //
                case PnpUtilOption.Enumerate:
                    return "/e";

                case PnpUtilOption.Delete:
                    return "/d " + target;

                case PnpUtilOption.ForceDelete:
                    return "/f /d " + target;

                case PnpUtilOption.Add:
                    return GetAddArguments(target, install: false);

                case PnpUtilOption.AddInstall:
                    return GetAddArguments(target, install: true);

                default:
                    throw new NotSupportedException($"Unsupported PnpUtilOption on pre-Windows 11: {option}");
            }
        }

        private static bool PnpUtilHelper(PnpUtilOption option, string infName, string destinationPath, ref string output, out int exitCode)
        {
            bool retVal = true;
            bool fDebugPrintOutput = false;
            bool isWin11OrNewer = DSEFormHelper.IsWin11OrNewer;
            exitCode = -1;

            //
            // Setup the process with the ProcessStartInfo class.
            //
            ProcessStartInfo start = new ProcessStartInfo
            {
                FileName = "pnputil.exe" /* exe name.*/,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                CreateNoWindow = true,
                WindowStyle = ProcessWindowStyle.Hidden,
                Arguments = BuildArguments(option, infName, destinationPath, isWin11OrNewer)
            };

            if (isWin11OrNewer && option == PnpUtilOption.Enumerate)
            {
                start.StandardOutputEncoding = Encoding.UTF8;
            }

            if (option == PnpUtilOption.Add || option == PnpUtilOption.AddInstall)
            {
                fDebugPrintOutput = true;
                start.WorkingDirectory = Path.GetDirectoryName(infName);
                Trace.TraceInformation($"[{option}] workDir = {start.WorkingDirectory}, arguments = {start.Arguments}");
            }

            //
            // Start the process.
            //
            try
            {
                using (Process process = Process.Start(start))
                {
                    if (process == null)
                    {
                        throw new InvalidOperationException($"Failed to start process: {start.FileName}");
                    }

                    //
                    // Read in all the text from the process with the StreamReader.
                    //
                    using (StreamReader reader = process.StandardOutput)
                    {
                        string result = reader.ReadToEnd();
                        process.WaitForExit();
                        exitCode = process.ExitCode;
                        output = result;

                        if (fDebugPrintOutput)
                        {
                            Trace.TraceInformation($"[Result_start] ---- {Environment.NewLine}{result}[----- Result_End]");
                        }

                        if (isWin11OrNewer)
                        {
                            bool rebootAllowed = option == PnpUtilOption.Delete
                                || option == PnpUtilOption.ForceDelete
                                || option == PnpUtilOption.Add
                                || option == PnpUtilOption.AddInstall;

                            retVal = exitCode == 0 || (rebootAllowed && exitCode == ErrorSuccessRebootRequired);
                            if (!retVal && exitCode != ErrorNoMoreItems)
                            {
                                Trace.TraceError($"pnputil.exe failed for {option} (exit code {exitCode}): {result}");
                            }
                        }
                        else
                        {
                            if (option == PnpUtilOption.Delete || option == PnpUtilOption.ForceDelete)
                            {
                                // [jenda_] Really don't know, how to recognize error without language-specific string recognition :(
                                // [jenda_] But those errors should contain ":"
                                if (output.Contains(":"))     //"Deleting the driver package failed"
                                {
                                    retVal = false;
                                }
                            }

                            if (option == PnpUtilOption.Add || option == PnpUtilOption.AddInstall)
                            {
                                /* [jenda_]
                                 This regex should recognize (~) this pattern:
                                 * MS PnP blah blah
                                 * 
                                 * blah blah blah
                                 * blah blah (...)
                                 * 
                                 * blah blah:    *number*
                                 * blah blah blah:    *number*
                                 * 
                                 */
                                Match matchResult = AddResultRegex.Match(output);

                                if (matchResult.Success)    // [jenda_] regex recognized successfully
                                {
                                    // [jenda_] if trying to add "0" packages or if number packages and number added packages differs
                                    if (matchResult.Groups[1].Value == "0" || matchResult.Groups[1].Value != matchResult.Groups[2].Value)
                                    {
                                        Trace.TraceError($"Failed to add {infName}");
                                        retVal = false;
                                    }
                                }
                                else
                                {
                                    Trace.TraceError($"Unknown response while trying to add {infName}");
                                    retVal = false;
                                }
                            }
                        }
                    }
                }
            }
            catch (Exception ex) when (
            ex is Win32Exception
            || ex is IOException
            || ex is InvalidOperationException)
            {
                // dont catch all exceptions -- but will do for our needs!
                Trace.TraceError(ex.ToString());
                output = "";
                retVal = false;
            }

            return retVal;
        }

        public bool ExportDriver(DriverStoreEntry driverStoreEntry, string destinationPath)
        {
            if (!DSEFormHelper.IsWin11OrNewer)
            {
                throw new NotSupportedException();
            }

            if (driverStoreEntry == null)
            {
                throw new ArgumentNullException(nameof(driverStoreEntry));
            }

            if (string.IsNullOrWhiteSpace(destinationPath))
            {
                throw new ArgumentException("Destination path cannot be null or empty.", nameof(destinationPath));
            }

            string targetPath = GetUniqueExportFolderPath(driverStoreEntry, destinationPath);
            Directory.CreateDirectory(targetPath);

            string output = "";
            return PnpUtilHelper(PnpUtilOption.Export, driverStoreEntry.DriverPublishedName, targetPath, ref output, out _);
        }

        private static string GetUniqueExportFolderPath(DriverStoreEntry driverStoreEntry, string destinationPath)
        {
            string folderName = driverStoreEntry.GetDriversBackupFolderName(Properties.Settings.Default.OnlyExportBareDriver);
            string targetPath = Path.Combine(destinationPath, folderName);

            // Distinct packages can share a device class, name and version (two GPU INFs for the
            // same card), so the folder name is not unique. Never write into an existing export.
            for (int suffix = 1; Directory.Exists(targetPath); suffix++)
            {
                targetPath = Path.Combine(destinationPath, $"{folderName}_{suffix}");
            }

            return targetPath;
        }

        public bool ExportAllDrivers(string destinationPath)
        {
            if (!DSEFormHelper.IsWin11OrNewer)
            {
                throw new NotSupportedException();
            }

            if (string.IsNullOrWhiteSpace(destinationPath))
            {
                throw new ArgumentException("Destination path cannot be null or empty.", nameof(destinationPath));
            }

            if (!Directory.Exists(destinationPath))
            {
                Directory.CreateDirectory(destinationPath);
            }

            string output = "";
            return PnpUtilHelper(PnpUtilOption.ExportAll, null, destinationPath, ref output, out _);
        }
    }
}
