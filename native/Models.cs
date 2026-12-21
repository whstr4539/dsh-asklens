using System;
using System.Collections.Generic;

namespace DshSelect
{
    // Model choices sent by the host. Credentials and API settings never leave DSH.
    internal sealed class HelperModel
    {
        public string Provider = "";
        public string ProviderName = "";
        public string Model = "";
        public string Name = "";
        public string DefaultEffort = "";
        public List<string> InputModalities = new List<string>();
        public List<HelperEffort> Efforts = new List<HelperEffort>();

        public bool SupportsImage
        {
            get
            {
                for (int i = 0; i < InputModalities.Count; i++)
                {
                    if (string.Equals(InputModalities[i], "image", StringComparison.OrdinalIgnoreCase)) return true;
                }
                return false;
            }
        }
    }

    internal sealed class HelperEffort
    {
        public string Id = "";
        public string Name = "";
    }

    // Only what the native selection helper needs. DSH still owns credentials,
    // provider connections and prompt configuration.
    internal sealed class HelperConfig
    {
        public string TranslateTarget = "zh";
        public string ScreenshotDir = "";
        public string ModelProvider = "";
        public string Model = "";
        public string ReasoningEffort = "inherit";
        public List<HelperModel> Models = new List<HelperModel>();
        public string DefaultModelProvider = "";
        public string DefaultModel = "";
        public string DefaultModelName = "";
        public string DefaultProviderName = "";
        public string DefaultReasoningEffort = "";
        public int MinChars = 1;
        public int MaxChars = 8000;
        public bool ClipboardFallback = true;
        public HashSet<string> ExcludedApps = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "mstsc.exe", "vmware.exe", "VirtualBoxVM.exe", "SnippingTool.exe", "ScreenClippingHost.exe"
        };

        public bool ResolveDarkMode()
        {
            return NativeMethods.IsSystemDarkMode();
        }

        public void ApplyFromDictionary(Dictionary<string, object> dict)
        {
            if (dict == null) return;
            object value;

            if (dict.TryGetValue("translateTarget", out value) && value is string)
            {
                string target = ((string)value).Trim().ToLowerInvariant();
                if (target == "auto" || target == "zh" || target == "en" || target == "ja")
                    TranslateTarget = target;
            }
            if (dict.TryGetValue("screenshotDir", out value) && value is string)
            {
                ScreenshotDir = ((string)value).Trim();
            }
            if (dict.TryGetValue("modelProvider", out value) && value is string)
            {
                ModelProvider = ((string)value).Trim();
            }
            if (dict.TryGetValue("model", out value) && value is string)
            {
                Model = ((string)value).Trim();
            }
            if (string.IsNullOrEmpty(ModelProvider) || string.IsNullOrEmpty(Model))
            {
                ModelProvider = "";
                Model = "";
            }
            if (dict.TryGetValue("reasoningEffort", out value) && value is string)
            {
                string effort = ((string)value).Trim().ToLowerInvariant();
                ReasoningEffort = string.IsNullOrEmpty(effort) ? "inherit" : effort;
            }
            if (dict.TryGetValue("defaultModel", out value))
            {
                var defaultModel = value as Dictionary<string, object>;
                if (defaultModel == null)
                {
                    DefaultModelProvider = "";
                    DefaultModel = "";
                    DefaultModelName = "";
                    DefaultProviderName = "";
                    DefaultReasoningEffort = "";
                }
                else
                {
                    DefaultModelProvider = Field(defaultModel, "provider");
                    DefaultModel = Field(defaultModel, "model");
                    DefaultModelName = Field(defaultModel, "name");
                    DefaultProviderName = Field(defaultModel, "providerName");
                    DefaultReasoningEffort = Field(defaultModel, "reasoningEffort");
                }
            }
            if (dict.TryGetValue("models", out value))
            {
                var nextModels = new List<HelperModel>();
                foreach (var item in ToObjectArray(value))
                {
                    var map = item as Dictionary<string, object>;
                    if (map == null) continue;
                    var model = new HelperModel
                    {
                        Provider = Field(map, "provider"),
                        ProviderName = Field(map, "providerName"),
                        Model = Field(map, "model"),
                        Name = Field(map, "name"),
                        DefaultEffort = Field(map, "defaultEffort")
                    };
                    if (string.IsNullOrEmpty(model.Provider) || string.IsNullOrEmpty(model.Model)) continue;

                    object modalitiesValue;
                    if (map.TryGetValue("inputModalities", out modalitiesValue))
                    {
                        foreach (var modality in ToObjectArray(modalitiesValue))
                        {
                            if (modality is string && !string.IsNullOrWhiteSpace((string)modality))
                                model.InputModalities.Add(((string)modality).Trim().ToLowerInvariant());
                        }
                    }
                    object effortsValue;
                    if (map.TryGetValue("efforts", out effortsValue))
                    {
                        foreach (var effortItem in ToObjectArray(effortsValue))
                        {
                            var effortMap = effortItem as Dictionary<string, object>;
                            if (effortMap == null) continue;
                            var effort = new HelperEffort
                            {
                                Id = Field(effortMap, "id"),
                                Name = Field(effortMap, "name")
                            };
                            if (!string.IsNullOrEmpty(effort.Id)) model.Efforts.Add(effort);
                        }
                    }
                    nextModels.Add(model);
                }
                Models = nextModels;
            }
            if (dict.TryGetValue("maxChars", out value))
            {
                int parsed;
                if (TryInteger(value, out parsed) && parsed >= 200 && parsed <= 32000) MaxChars = parsed;
            }
            if (dict.TryGetValue("minChars", out value))
            {
                int parsed;
                if (TryInteger(value, out parsed) && parsed >= 1 && parsed <= 50) MinChars = parsed;
            }
            if (dict.TryGetValue("clipboardFallback", out value) && value is bool)
            {
                ClipboardFallback = (bool)value;
            }
            if (dict.TryGetValue("excludedApps", out value))
            {
                var next = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var item in ToObjectArray(value))
                {
                    if (item is string && !string.IsNullOrWhiteSpace((string)item))
                    {
                        string name = ((string)item).Trim();
                        if (name.Length > 0) next.Add(name);
                    }
                }
                if (next.Count > 0) ExcludedApps = next;
            }
        }

        public static string Field(Dictionary<string, object> dict, string key)
        {
            object value;
            if (dict == null || !dict.TryGetValue(key, out value)) return "";
            return value is string ? ((string)value).Trim() : value == null ? "" : value.ToString().Trim();
        }

        public static bool Flag(Dictionary<string, object> dict, string key)
        {
            object value;
            if (dict == null || !dict.TryGetValue(key, out value)) return false;
            return value is bool && (bool)value;
        }

        private static bool TryInteger(object value, out int result)
        {
            result = 0;
            if (value is int) { result = (int)value; return true; }
            if (value is long) { result = (int)(long)value; return true; }
            if (value is decimal) { result = (int)(decimal)value; return true; }
            if (value is string && int.TryParse((string)value, out result)) return true;
            return false;
        }

        private static object[] ToObjectArray(object value)
        {
            if (value is object[]) return (object[])value;
            if (value is System.Collections.ArrayList) return ((System.Collections.ArrayList)value).ToArray();
            return new object[0];
        }
    }
}
