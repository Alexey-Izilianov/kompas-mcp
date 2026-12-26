// atlas-kompas-bridge — каркас Linux-моста КОМПАС-3D v24 → ATLAS.
// Контракт и точки интеграции описаны в ../README.md.
// Вызовы KsAPI выполняются только при HAVE_KSAPI и требуют проверки на стенде.

#include <cstdio>
#include <cstdlib>
#include <fstream>
#include <iostream>
#include <sstream>
#include <string>
#include <vector>

#ifdef HAVE_KSAPI
#include <KsAPI.h>
#endif

namespace {

struct Component {
    std::string designation;
    std::string name;
    double quantity = 0;
    std::string unit = "796";
    int position = 0;
    std::string section;
    int level = 1;
};

struct Package {
    std::string designation;
    std::string name;
    std::string fileName;
    unsigned long long fileSize = 0;
    std::vector<Component> components;
};

std::string escape(const std::string& value) {
    std::string out;
    out.reserve(value.size() + 8);
    for (unsigned char ch : value) {
        switch (ch) {
        case '"': out += "\\\""; break;
        case '\\': out += "\\\\"; break;
        case '\n': out += "\\n"; break;
        case '\r': out += "\\r"; break;
        case '\t': out += "\\t"; break;
        default:
            if (ch < 0x20) {
                char buf[8];
                std::snprintf(buf, sizeof(buf), "\\u%04x", ch);
                out += buf;
            } else {
                out += static_cast<char>(ch);
            }
        }
    }
    return out;
}

std::string quote(const std::string& value) { return "\"" + escape(value) + "\""; }

bool readAssembly(const std::string& path, Package& package) {
#ifdef HAVE_KSAPI
    // TODO: реализовать на целевом стенде:
    // 1) LoadKompasLibrary / IApplication (см. документацию SDK);
    // 2) открыть path невидимо;
    // 3) IKompasDocument3D::TopPart → Marking/Name;
    // 4) только прямые компоненты: IPart7::Parts / PartCollection(true);
    // 5) сгруппировать по файлу, посчитать вставки, заполнить позиции и разделы.
    (void)path;
    (void)package;
    std::cerr << "KsAPI: readAssembly ещё не реализован для этого SDK\n";
    return false;
#else
    (void)path;
    (void)package;
    std::cerr << "Сборка без KsAPI: укажите KOMPAS_SDK с KsAPI.h\n";
    return false;
#endif
}

std::string packageJson(const Package& package, const std::string& packageId) {
    std::ostringstream out;
    out << "{";
    out << "\"formatVersion\":2,";
    out << "\"packageId\":" << quote(packageId) << ",";
    out << "\"source\":{\"system\":\"KOMPAS-3D\"},";
    out << "\"document\":{\"designation\":" << quote(package.designation)
        << ",\"name\":" << quote(package.name);
    if (!package.fileName.empty()) {
        out << ",\"file\":{\"name\":" << quote(package.fileName)
            << ",\"size\":" << package.fileSize << "}";
    }
    out << "},";
    out << "\"designation\":" << quote(package.designation) << ",";
    out << "\"components\":[";
    for (std::size_t i = 0; i < package.components.size(); ++i) {
        const Component& c = package.components[i];
        if (i) out << ",";
        out << "{\"designation\":" << quote(c.designation)
            << ",\"name\":" << quote(c.name)
            << ",\"quantity\":" << c.quantity
            << ",\"unit\":" << quote(c.unit)
            << ",\"positionNo\":" << c.position
            << ",\"specSection\":" << quote(c.section)
            << ",\"level\":" << c.level << "}";
    }
    out << "]}";
    return out.str();
}

std::string arg(int argc, char** argv, const std::string& name) {
    for (int i = 1; i + 1 < argc; ++i)
        if (argv[i] == name) return argv[i + 1];
    return {};
}

} // namespace

int main(int argc, char** argv) {
    std::string input = arg(argc, argv, "--package");
    std::string output = arg(argc, argv, "--out");
    if (input.empty() || output.empty()) {
        std::cerr << "Использование: atlas-kompas-bridge --package <сборка.a3d> --out <пакет.json>\n";
        return 2;
    }
    Package package;
    if (!readAssembly(input, package)) return 1;
    std::ofstream file(output, std::ios::binary);
    if (!file) {
        std::cerr << "Не удалось открыть файл: " << output << "\n";
        return 1;
    }
    // packageId выдаёт мост; для каркаса — имя и время не используются, оставьте UUID из SDK.
    file << packageJson(package, "00000000-0000-4000-8000-000000000000");
    return 0;
}
