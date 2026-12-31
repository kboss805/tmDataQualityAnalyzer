/**
 * @file textfile.h
 * @brief Reading of small text files as UTF-8, and a few path helpers.
 *
 * The settings reader (`TomlDocument`, which also reads the step files for
 * `parseStepConfig`) must read the encodings Notepad writes, which
 * reading the bytes with the standard library does not handle, so that handling lives
 * here: a UTF-8 byte-order mark is skipped, and UTF-16 (little
 * or big endian, BOM required) is decoded. A file with no BOM is taken to be UTF-8.
 *
 * Pinned by tests/core/test_textfile.cpp, test_tomldocument.cpp and the
 * `parseStepConfig` cases in test_stepconfigfile.cpp.
 */

#ifndef TEXTFILE_H
#define TEXTFILE_H

#include <cstddef>
#include <cstdint>
#include <filesystem>
#include <string>

namespace textfile {

/// What a file starts with that says how its text is encoded.
enum class ByteOrderMark
{
    None,              ///< No mark: the text is taken to be UTF-8.
    Utf8,              ///< EF BB BF, three bytes to skip.
    Utf16LittleEndian, ///< FF FE, two bytes to skip.
    Utf16BigEndian,    ///< FE FF, two bytes to skip.
};

/// The mark that the first @p size bytes at @p head begin with (three bytes are enough to tell). The one place
/// the marks are recognized: `decodeText` and the CSV reader, which streams a file instead of reading it whole,
/// both ask it.
ByteOrderMark byteOrderMark(const unsigned char* head, std::size_t size);

/// The largest file readText() reads. It reads the settings files (frame sync, receiver parameters, a step file),
/// which are kilobytes, and holds one whole and decoded: a file past this is not one of them.
inline constexpr std::uintmax_t kMaxTextFileBytes = 4u * 1024u * 1024u;

/// The whole file as UTF-8 text, BOM handled. @return false if it cannot be opened or is larger than
/// `kMaxTextFileBytes`, leaving @p out untouched.
bool readText(const std::filesystem::path& path, std::string& out);

/// @p bytes as UTF-8: a UTF-8 BOM is dropped, UTF-16 with a BOM is transcoded (an
/// unpaired surrogate becomes U+FFFD), anything else is returned as it is.
std::string decodeText(const std::string& bytes);

/// The file-name part of @p path as UTF-8, for messages.
std::string utf8FileName(const std::filesystem::path& path);

/// Why the C runtime last refused a file, as text ("permission denied", "no such file or directory", "no space
/// left on device"): its `errno`, for the message about a file that would not open or take a write, so that a file
/// open in another program does not read as a full disk. Set `errno` to 0 before the open and ask at once after the
/// failure. "the system gave no reason" when the runtime set none.
std::string lastFileError();

/// The two reasons a writer gives, each with `lastFileError()`: the file would not open, and it did not take it all.
std::string notCreated();
std::string notFullyWritten();

/// A path from UTF-8 text, losslessly. `std::filesystem::path(std::string)` would read
/// the bytes in the ANSI code page on Windows.
std::filesystem::path pathFromUtf8(const std::string& utf8);

} // namespace textfile

#endif // TEXTFILE_H
