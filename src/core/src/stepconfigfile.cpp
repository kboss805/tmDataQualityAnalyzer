/**
 * @file stepconfigfile.cpp
 * @brief Implementation of the step-config file reader.
 */

#include "stepconfigfile.h"

#include <cmath>
#include <filesystem>
#include <format>
#include <string>
#include <system_error>
#include <vector>

#include "constants.h"
#include "textfile.h"
#include "textparse.h"
#include "tomldocument.h"

bool parseStepConfig(const std::filesystem::path& path, std::vector<StepDefinition>& out, std::string& error)
{
    out.clear();

    const TomlDocument doc = TomlDocument::load(path);
    if (!doc.ok())
    {
        error = "Could not open step-config file '" + textfile::utf8FileName(path) + "'.";
        return false;
    }

    // Each `[[Step]]` entry is one step. The key is matched without regard to case, a value that does not read as a
    // number is skipped (so an earlier good one stands), and the last good one wins. Values arrive as written, quotes
    // included, so `db = "6"` is not a number here. A step left with no level refuses the file: read as 0 dB it
    // calibrated to a level nobody gave.
    const std::vector<const TomlDocument::Table*> tables = doc.tables("step");
    if (tables.size() > kMaxSteps)
    {
        error = std::format("'{}' has {} steps: more than the {} a step file may have.", textfile::utf8FileName(path),
                            tables.size(), kMaxSteps);
        return false;
    }
    for (const TomlDocument::Table* table : tables)
    {
        StepDefinition step;
        bool has_db = false;
        for (const auto& [key, value] : table->entries)
        {
            double num = 0.0;
            if (textparse::asciiLower(key) == "db" && textparse::parseDouble(value, num) && std::isfinite(num))
            {
                step.db = num;
                has_db = true;
            }
        }
        if (!has_db)
        {
            error = std::format("Step {} in '{}' has no db value that reads as a number.", out.size() + 1,
                                textfile::utf8FileName(path));
            out.clear();
            return false;
        }
        out.push_back(step);
    }

    // The plateaus of a sweep are paired with the steps in order, so the levels must go one way: all up or all down.
    bool rises = false;
    bool falls = false;
    for (std::size_t i = 1; i < out.size(); ++i)
    {
        rises = rises || out[i].db > out[i - 1].db;
        falls = falls || out[i].db < out[i - 1].db;
        if (rises && falls)
        {
            error = std::format("Step {} in '{}' turns the dB levels back: they must go one way, up or down.", i + 1,
                                textfile::utf8FileName(path));
            out.clear();
            return false;
        }
    }

    if (out.empty())
    {
        error = "No [[Step]] entries found in '" + textfile::utf8FileName(path) + "'.";
        return false;
    }
    return true;
}

std::string initialStepConfigPath(const std::string& appRoot, const std::string& preferred)
{
    // A string-in, string-out function rather than a std::filesystem::path one: the result
    // is shown to the operator ("<root>/settings/rcvr_cals/default.toml"), and
    // path / "x" would put a backslash in the middle of that on Windows.
    auto isFile = [](const std::string& utf8) {
        std::error_code ec; // the throwing overload would turn a bad path into a crash
        return std::filesystem::is_regular_file(textfile::pathFromUtf8(utf8), ec);
    };

    // A reference that no longer resolves - a template written on another machine,
    // a moved settings tree - falls through to the default rather than opening
    // the dialog on a file that is not there.
    if (!preferred.empty() && isFile(preferred))
    {
        return preferred;
    }
    if (appRoot.empty())
    {
        return {};
    }
    const std::string fallback = appRoot + "/" + SettingsConstants::kSettingsDirName + "/"
                                 + SettingsConstants::kRcvrCalsDirName + "/"
                                 + SettingsConstants::kDefaultTomlFilename;
    return isFile(fallback) ? fallback : std::string();
}
