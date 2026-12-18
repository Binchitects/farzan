// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
using System.Text.Json;

namespace CoreIntel.Packs.Sources;

/// <summary>
/// A pack whose work directory a tool of this repository wrote from sources it fetched: a Markdown page per entry, and
/// index.json listing each page (its path, title and link) with the symbols it defines (name, kind, namespace,
/// signature), and the sources' versions and commits as the provenance. The parsing of each source's own format (XML,
/// OSCAL, qhelp) stays in that tool; the pack only reads what it wrote.
/// </summary>
public abstract class IndexedTexts : ISource
{
    public abstract string Name { get; }
    public abstract string RepoUrl { get; }
    public string Branch => "";
    public string Subtree => "";
    public abstract string License { get; }
    public abstract string LicenseUrl { get; }
    public abstract string Attribution { get; }
    public virtual IReadOnlyList<(string Name, string Prefix)> Facets => [];

    /// <summary>The tool that writes the work directory, for the message when it has not.</summary>
    protected abstract string Writer { get; }

    sealed record SymbolEntry(string Name, string Kind, string Namespace, string Signature);

    sealed record Entry(string Path, string Title, string Url, List<SymbolEntry> Symbols);

    sealed record Index(string Provenance, List<Entry> Docs, List<AffectedRange>? Affected);

    static readonly JsonSerializerOptions Json = new() { PropertyNameCaseInsensitive = true, PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower };

    Index Load(string root)
    {
        var path = Path.Combine(root, "index.json");
        if (!File.Exists(path)) throw new FileNotFoundException($"{path}: write it with {Writer} {root}");
        return JsonSerializer.Deserialize<Index>(File.ReadAllText(path), Json) ?? throw new InvalidDataException($"{path} is empty");
    }

    /// <summary>Not a checkout: the sources' versions and commits, as the tool recorded them.</summary>
    public string? Provenance(string root) => Load(root).Provenance is { Length: > 0 } p ? p : null;

    public IEnumerable<Doc> IterDocs(string root)
    {
        foreach (var e in Load(root).Docs)
        {
            yield return new Doc(e.Path, e.Title, e.Url, "md", Walk.ReadText(Path.Combine(root, e.Path)));
        }
    }

    /// <summary>An advisories pack's rows of what each advisory affects (index.json's "affected"); none for the others.</summary>
    public IEnumerable<AffectedRange> IterAffected(string root) => Load(root).Affected ?? [];

    public IEnumerable<ApiSymbol> IterSymbols(string root)
    {
        foreach (var e in Load(root).Docs)
        {
            foreach (var s in e.Symbols)
            {
                yield return new ApiSymbol(s.Name, s.Kind, s.Namespace, e.Path, "", s.Signature);
            }
        }
    }
}

/// <summary>
/// The governance frameworks whose texts may be shared, each clause in its own words: NIST SP 800-53 Rev. 5, SP 800-171
/// Rev. 3, the Cybersecurity Framework 2.0 and the AI Risk Management Framework with its Playbook (works of the United
/// States government), and the EU AI Act (whose reuse the EU authorises). Arena's chat cites them beside the company's own
/// controls (docs/compliance). <c>tools/grc-catalogs.py --texts</c> writes the work directory from the downloaded sources,
/// with the sources' checksums as the provenance. A clause's id is its symbol ("AC-2", "03.01.01", "GV.OC-01",
/// "GOVERN 1.1", "Art.5"), and each framework is a facet a search can be kept to.
/// </summary>
public sealed class GrcTexts : IndexedTexts
{
    public override string Name => "grc";
    public override string RepoUrl => "https://github.com/usnistgov/oscal-content, https://airc.nist.gov/, https://eur-lex.europa.eu/eli/reg/2024/1689/oj";
    public override string License => "LicenseRef-US-Government-Public-Domain AND LicenseRef-EU-Decision-2011-833";
    public override string LicenseUrl => "https://eur-lex.europa.eu/content/legal-notice/legal-notice.html";
    public override string Attribution =>
        "NIST SP 800-53 Rev. 5, NIST SP 800-171 Rev. 3, the NIST Cybersecurity Framework 2.0 and the NIST AI Risk Management Framework 1.0 with its Playbook: " +
        "works of the United States government, not subject to copyright in the United States (17 U.S.C. 105), from NIST's OSCAL content and AI Resource Center. " +
        "Regulation (EU) 2024/1689 (the Artificial Intelligence Act): © European Union, https://eur-lex.europa.eu, reused under Commission Decision 2011/833/EU; " +
        "only the text published in the Official Journal of the European Union is authentic.";
    protected override string Writer => "tools/grc-catalogs.py --from <the downloaded sources> --texts";

    /// <summary>lang="nist80053" (and the others) keeps a search to that framework.</summary>
    public override IReadOnlyList<(string Name, string Prefix)> Facets =>
        [.. new[] { "nist80053", "nist800171", "nistcsf", "airmf", "euaiact" }.Select(f => (f, f + "/"))];
}

/// <summary>
/// ISO's catalogue of every deliverable, from ISO Open Data (ODC-By 1.0): a page per standard, technical specification,
/// technical report, guide, amendment and corrigendum, published, withdrawn, under development or cancelled, with its
/// titles, status and stage, edition, publication date, ICS codes, committee, what it replaces and what replaced it, and its
/// abstract as the open data gives it; a page per technical committee and per ICS code with their deliverables. The
/// standards' texts are ISO's and sold, so they are not in it; each page links to the standard's page on iso.org.
/// <c>tools/iso-catalog.py</c> writes the work directory from the open data's three files, with their checksums as the
/// provenance. A reference is a symbol ("ISO/IEC 27001:2022", "ISO/DIS 9001"), and so is the undated number on its current
/// edition ("ISO 9001", "ISO/IEC 27001", "ISO 27001"); so are committees ("ISO/TC 176") and ICS codes ("35.030"). Each
/// status is a facet, and the committees and the ICS too. ISO/IEC 27001's controls are named in docs/compliance, not here.
/// </summary>
public sealed class IsoCatalog : IndexedTexts
{
    public override string Name => "iso";
    public override string RepoUrl => "https://www.iso.org/open-data.html";
    public override string License => "ODC-By-1.0";
    public override string LicenseUrl => "https://opendatacommons.org/licenses/by/1-0/";
    public override string Attribution =>
        "Contains ISO Open Data (the datasets iso_deliverables_metadata, iso_technical_committees and iso_ics), © ISO, the International " +
        "Organization for Standardization, https://www.iso.org/open-data.html, made available under the Open Data Commons Attribution " +
        "License v1.0 (ODC-By 1.0, https://opendatacommons.org/licenses/by/1-0/). The standards' own texts are ISO's, sold by ISO, and not in this pack.";
    protected override string Writer => "tools/iso-catalog.py --from <ISO Open Data's three files> --out";

    /// <summary>lang="current", "withdrawn", "development" or "cancelled" keeps a search to deliverables of that status; "committees" and "ics" to those pages.</summary>
    public override IReadOnlyList<(string Name, string Prefix)> Facets =>
        [.. new[] { "current", "withdrawn", "development", "cancelled", "committees", "ics" }.Select(f => (f, f + "/"))];
}

/// <summary>
/// The Common Criteria in full: CC:2022 Parts 1 to 5 and the CEM:2022, CC and CEM 3.1 Revision 5, their errata, the CCRA's
/// supporting documents, and every Protection Profile, PP-Module, PP-Configuration and Supporting Document the CC portal
/// and NIAP list, with NIAP's Technical Decisions. A page per component (FCS_COP.1, ALC_FLR.2) holds its definition in each
/// edition, from the CC's own XML, and every PP that requires it and how (mandatory, conditionally mandatory, optional,
/// selection-based, objective, implementation-dependent, or in its assurance package), so "which PPs require FIA_UAU.2?"
/// is one lookup. A PP whose notice restricts reproduction, or whose copyright a company holds, is a page of its metadata,
/// link and requirements, without its text. <c>tools/cc-texts.py</c> fetches the sources and writes the work directory,
/// with the files' checksums as the provenance. Components, families, classes, EALs, PPs (their short names and scheme
/// identifiers) and Technical Decisions are symbols; each part is a facet.
/// </summary>
public sealed class CommonCriteriaTexts : IndexedTexts
{
    public override string Name => "commoncriteria";
    public override string RepoUrl => "https://www.commoncriteriaportal.org/, https://www.niap-ccevs.org/";
    public override string License => "LicenseRef-CCRA-CC-CEM-Notice AND LicenseRef-US-Government-Public-Domain AND LicenseRef-CC-Scheme-Publications";
    public override string LicenseUrl => "https://www.commoncriteriaportal.org/cc/";
    public override string Attribution =>
        "Common Criteria for Information Technology Security Evaluation (CC:2022 and CC 3.1 Revision 5) and the Common Methodology for " +
        "Information Technology Security Evaluation (CEM): copyright the governmental organizations of the CCRA, together with ISO/IEC for " +
        "the 2022 editions, whose Legal Notice and the CC portal grant every CC user the re-use and publication of their text " +
        "(https://www.commoncriteriaportal.org/cc/). Protection Profiles, PP-Modules, PP-Configurations and Supporting Documents: each " +
        "page names its document's source and terms; NIAP's are works of the United States government (17 U.S.C. 105); the schemes', " +
        "the CCRA's, SOG-IS's and ENISA's are their publications, free on their sites; the text of a document whose notice restricts " +
        "reproduction, or whose copyright a company holds, is not in this pack (its metadata and link are). NIAP's Technical Decisions: " +
        "https://www.niap-ccevs.org/technical-decisions.";
    protected override string Writer => "tools/cc-texts.py --from <what tools/cc-texts.py --fetch wrote> --out";

    /// <summary>lang="components" keeps a search to the components, "cc2022", "cem2022", "cc31" or "cem31" to that text,
    /// "ccra" to the CCRA's and the schemes' supporting documents, "pp" to the PPs, "sd" to their Supporting Documents and
    /// "td" to NIAP's Technical Decisions.</summary>
    public override IReadOnlyList<(string Name, string Prefix)> Facets =>
        [.. new[] { "components", "cc2022", "cem2022", "cc31", "cem31", "ccra", "pp", "sd", "td" }.Select(f => (f, f + "/"))];
}

/// <summary>
/// What is known of software weaknesses and how to find and fix them, for the security review and Fix it: MITRE's CWE and
/// CAPEC; OWASP's Cheat Sheet Series, ASVS 5.0, Web Security Testing Guide and Top 10s (web 2025 and 2021, API 2023, LLM
/// applications 2025); CodeQL's security queries' help (never its engine); and the analyzers' rules (.NET's security
/// rules, Bandit, gosec, eslint-plugin-security). <c>tools/fetch-security-sources.sh</c> fetches them and
/// <c>tools/security-texts.py</c> writes the work directory. Each entry's id is a symbol (CWE-89, CAPEC-66, V6.2.1,
/// WSTG-INJT-05, A05:2025, cs/sql-injection, CA2100, B608, G201, security/detect-object-injection), each source a facet,
/// and CodeQL's queries a facet per language.
/// </summary>
public sealed class SecurityTexts : IndexedTexts
{
    public override string Name => "security";
    public override string RepoUrl => "https://cwe.mitre.org/, https://capec.mitre.org/, https://github.com/OWASP, https://github.com/github/codeql";
    public override string License => "LicenseRef-MITRE-CWE-CAPEC-Terms AND CC-BY-SA-4.0 AND MIT AND CC-BY-4.0 AND Apache-2.0";
    public override string LicenseUrl => "https://cwe.mitre.org/about/termsofuse.html";
    public override string Attribution =>
        "CWE and CAPEC: Copyright © The MITRE Corporation, used under MITRE's terms of use (cwe.mitre.org/about/termsofuse.html, capec.mitre.org/about/termsofuse.html). " +
        "The OWASP Cheat Sheet Series, Application Security Verification Standard 5.0, Web Security Testing Guide, Top 10 (2025, 2021), API Security Top 10 2023 " +
        "and Top 10 for LLM Applications 2025: © the OWASP Foundation and its contributors, under CC BY-SA 4.0; this pack's pages of them are shared alike. " +
        "CodeQL's query help: © GitHub, Inc., MIT. .NET's code analysis documentation: © Microsoft, CC BY 4.0. Bandit: © the PyCQA, Apache-2.0. " +
        "gosec: © the securego authors, Apache-2.0. eslint-plugin-security: © the eslint-community authors, Apache-2.0. Each page names its source.";
    protected override string Writer => "tools/security-texts.py --from .packwork/docsrc/security --out";

    static readonly string[] CodeQlLanguages = ["actions", "cpp", "csharp", "go", "java", "javascript", "python", "ruby", "rust", "swift"];

    /// <summary>lang="cwe", "cwe-top25", "asvs", "codeql-csharp" (and the others) keeps a search to that source.</summary>
    public override IReadOnlyList<(string Name, string Prefix)> Facets =>
    [
        ("cwe", "cwe/"), ("cwe-top25", "cwe/top25/"), ("capec", "capec/"), ("cheatsheets", "cheatsheets/"), ("asvs", "asvs/"), ("wstg", "wstg/"),
        ("top10", "top10/"), ("api-top10", "api-top10/"), ("llm-top10", "llm-top10/"), ("codeql", "codeql/"),
        .. CodeQlLanguages.Select(l => ($"codeql-{l}", $"codeql/{l}/")),
        ("dotnet-rules", "dotnet-rules/"), ("bandit", "bandit/"), ("gosec", "gosec/"), ("eslint-security", "eslint-security/"),
    ];
}

/// <summary>
/// Known vulnerabilities in packages, renewed each day: GitHub's reviewed security advisories (CC BY 4.0) for npm, NuGet,
/// PyPI, Maven, Go, crates.io, RubyGems, Packagist and the rest, each marked when CISA's Known Exploited Vulnerabilities
/// catalog lists its CVE. <c>core-intel pack renew</c> (CoreIntel.Deps.Advisories) fetches them and writes the work directory: a
/// page per advisory (its GHSA id and CVEs as symbols, its ecosystem a facet) and the table of the
/// versions each affects and the versions that fix them, which deps_check matches a repository's locked versions against.
/// </summary>
public sealed class AdvisoriesTexts : IndexedTexts
{
    public override string Name => "advisories";
    public override string RepoUrl => "https://github.com/github/advisory-database, https://www.cisa.gov/known-exploited-vulnerabilities-catalog";
    public override string License => "CC-BY-4.0 AND LicenseRef-US-Government-Public-Domain";
    public override string LicenseUrl => "https://github.com/github/advisory-database/blob/main/LICENSE.md";
    public override string Attribution =>
        "The GitHub Advisory Database (github/advisory-database), © GitHub, Inc., under CC BY 4.0: GitHub-reviewed advisories in the OSV format. " +
        "CISA's Known Exploited Vulnerabilities catalog, a work of the United States government.";
    protected override string Writer => "core-intel pack renew (which fetches and writes it) instead of building";

    /// <summary>lang="npm", "nuget", "pypi", "maven", "go", "crates", "rubygems", "packagist" or "other" keeps a search to that ecosystem.</summary>
    public override IReadOnlyList<(string Name, string Prefix)> Facets =>
        [.. new[] { "npm", "nuget", "pypi", "maven", "go", "crates", "rubygems", "packagist", "other" }.Select(f => (f, f + "/"))];
}

/// <summary>
/// The Rust documentation: the Book, the Reference, Rust by Example, the Cargo Book, the Rustonomicon, the Edition Guide, the
/// Async Book, the rustc book with its lint listing, the Unstable Book, the Style Guide and Clippy's book, the standard library
/// (std, core and alloc) as rustdoc renders it, and the error index. <c>tools/dev-docs-packs.py</c> fetches them (git, and the
/// rust-docs component of the stable toolchain) and writes the work directory, with the sources' commits and the component's
/// SHA-256 as the provenance. Paths are symbols ("std::vec::Vec", "Vec::push", "Vec"), so are error codes ("E0382") and
/// rustc's lints; each book is a facet.
/// </summary>
public sealed class RustDocs : IndexedTexts
{
    public override string Name => "rust";
    public override string RepoUrl => "https://github.com/rust-lang, https://doc.rust-lang.org/";
    public override string License => "MIT OR Apache-2.0";
    public override string LicenseUrl => "https://www.rust-lang.org/policies/licenses";
    public override string Attribution =>
        "The Rust Book, Reference, Rust by Example, Cargo Book, Rustonomicon, Edition Guide, Async Book, rustc book, Unstable Book, Style Guide, " +
        "Clippy book, standard library documentation and error index: © The Rust Project Developers, dual-licensed under the MIT and Apache-2.0 licenses " +
        "(https://www.rust-lang.org/policies/licenses). Each page links to its page on doc.rust-lang.org.";
    protected override string Writer => "tools/dev-docs-packs.py --pack rust --from <what --fetch wrote> --out";

    /// <summary>lang="rust-book", "rust-reference", "rust-std", "rust-cargo", "rust-errors" (and the others) keeps a search to that source; a facet's name carries its pack's, since a lang also names the packs declaring it.</summary>
    public override IReadOnlyList<(string Name, string Prefix)> Facets =>
        [.. new[] { "book", "reference", "rust-by-example", "cargo", "nomicon", "edition-guide", "async-book", "rustc", "unstable-book", "style-guide",
                    "clippy", "std", "core", "alloc", "errors" }.Select(f => (f.StartsWith("rust") ? f : $"rust-{f}", f + "/"))];
}

/// <summary>
/// The Go documentation: the language specification and memory model, Effective Go, the module reference, the guides and release
/// notes of go.dev/doc, the Tour of Go, the go command's documentation and the doc comments of every exported name of the standard
/// library. <c>tools/dev-docs-packs.py</c> fetches go.dev's source and the Go source at the newest release's tag and writes the
/// work directory, with their commits as the provenance. Packages ("net/http"), their names ("net/http.Client", "http.Client.Do")
/// and the go commands ("go build") are symbols; each source is a facet.
/// </summary>
public sealed class GoDocs : IndexedTexts
{
    public override string Name => "golang";
    public override string RepoUrl => "https://github.com/golang/go, https://github.com/golang/website";
    public override string License => "BSD-3-Clause AND CC-BY-4.0";
    public override string LicenseUrl => "https://go.dev/LICENSE";
    public override string Attribution =>
        "The Go language specification, memory model, standard library documentation and go command documentation: © The Go Authors, BSD-3-Clause " +
        "(https://go.dev/LICENSE). The text of go.dev (Effective Go, the module reference, guides, release notes, the Tour of Go): " +
        "© The Go Authors, licensed under CC BY 4.0 (https://creativecommons.org/licenses/by/4.0/), code samples under BSD-3-Clause (https://go.dev/copyright).";
    protected override string Writer => "tools/dev-docs-packs.py --pack golang --from <what --fetch wrote> --out";

    /// <summary>lang="go-ref" (specification, memory model, modules), "go-doc", "go-tour", "go-std" or "go-cmd" keeps a search to that source.</summary>
    public override IReadOnlyList<(string Name, string Prefix)> Facets =>
        [("go-ref", "ref/"), ("go-doc", "doc/"), ("go-tour", "tour/"), ("go-std", "std/"), ("go-cmd", "cmd-go/")];
}

/// <summary>
/// Virtualization and containers, from documentation under open licences: Docker (the manuals, the CLI reference, the Dockerfile and
/// Compose file references), the Compose Specification, Moby, Podman, Buildah and Skopeo's manual pages, Kubernetes, kind and K3s,
/// containerd, the OCI image, runtime and distribution specifications, Microsoft's Hyper-V documentation, VMware's open API clients
/// (govmomi and govc, pyvmomi) and libvirt. Not taken: QEMU's docs, the VirtualBox manual (GPL-3.0),
/// Proxmox VE's (GFDL-1.3), Vagrant's (MIT), and VMware's product documentation (proprietary).
/// <c>tools/dev-docs-packs.py</c> fetches them and writes the work directory, with the sources' commits as the provenance. Commands
/// ("docker run", "podman-run", "podman run", "govc vm.create") and Dockerfile instructions ("FROM") are symbols; each source is a facet.
/// </summary>
public sealed class VirtualizationDocs : IndexedTexts
{
    public override string Name => "virtualization";
    public override string RepoUrl => "https://github.com/docker/docs, https://github.com/containers/podman, https://github.com/kubernetes/website, https://github.com/libvirt/libvirt";
    public override string License => "Apache-2.0 AND CC-BY-4.0 AND LGPL-2.1-or-later";
    public override string LicenseUrl => "https://www.apache.org/licenses/LICENSE-2.0";
    public override string Attribution =>
        "Docker documentation and CLI reference (docker/docs), the Compose Specification, Moby, Podman, Buildah and Skopeo, kind, containerd, the OCI " +
        "specifications, govmomi and pyvmomi: © their authors and the Linux Foundation or CNCF projects, Apache-2.0 (https://www.apache.org/licenses/LICENSE-2.0). " +
        "Kubernetes documentation: © The Kubernetes Authors, CC BY 4.0. K3s documentation: © k3s-io contributors, CC BY 4.0. containerd's docs folder: © the containerd authors, CC BY 4.0. Hyper-V documentation: " +
        "© Microsoft, CC BY 4.0 (github.com/MicrosoftDocs). libvirt's documentation: © the libvirt project, LGPL-2.1-or-later (the text only; no libvirt code is in this pack). " +
        "Not in this pack: QEMU's, VirtualBox's, Proxmox VE's and Vagrant's documentation (not taken), and VMware's product documentation (proprietary). " +
        "Each page names its source and links to it.";
    protected override string Writer => "tools/dev-docs-packs.py --pack virtualization --from <what --fetch wrote> --out";

    /// <summary>lang="docker", "podman", "kubernetes", "oci", "hyper-v", "vmware" (and the others) keeps a search to that source; "docker/cli" to Docker's CLI reference.</summary>
    public override IReadOnlyList<(string Name, string Prefix)> Facets =>
        [.. new[] { "docker", "compose-spec", "moby", "podman", "buildah", "skopeo", "kubernetes", "kind", "k3s", "containerd", "oci", "hyper-v",
                    "hyper-v-server", "vmware", "libvirt" }.Select(f => (f, f + "/")), ("docker-cli", "docker/cli/")];
}

/// <summary>
/// Java SE 8 to the newest release, from openly licensed sources: the doc comments of every public API of the long-term releases
/// since 8 and of the newest release (Eclipse Temurin's src.zip), what each release added to the language and the API and what is
/// gone, the manual pages of java, javac, jshell, jlink and the other commands (openjdk/jdk), and Maven's guides. Oracle's
/// documentation and the language and virtual machine specifications may not be redistributed, openjdk.org's terms forbid
/// fetching the JEPs by program, and Gradle's manual is non-commercial: none of them is in it. <c>tools/java-docs.py</c> fetches
/// the sources and writes the work directory, with the builds' names and the repositories' commits as the provenance. Types
/// ("java.util.stream.Stream", "Stream"), members ("Stream.toList", "java.lang.Thread.ofVirtual"), packages, commands and releases
/// ("Java 21") are symbols; every member says the release it came in.
/// </summary>
public sealed class JavaDocs : IndexedTexts
{
    public override string Name => "java";
    public override string RepoUrl => "https://github.com/openjdk/jdk, https://github.com/adoptium, https://github.com/apache/maven-site";
    public override string License => "GPL-2.0-only WITH Classpath-exception-2.0 AND GPL-2.0-only AND Apache-2.0";
    public override string LicenseUrl => "https://openjdk.org/legal/gplv2+ce.html";
    public override string Attribution =>
        "Java API documentation: the doc comments of the OpenJDK sources, © Oracle and/or its affiliates and others, GNU General Public License " +
        "version 2 only with the Classpath Exception, as shipped in the src.zip of the Eclipse Temurin builds (github.com/adoptium) named in this " +
        "pack's source versions. JDK manual pages: © Oracle and/or its affiliates, GNU General Public License version 2 only (github.com/openjdk/jdk). " +
        "Both were changed by Farzan Arena's tools/java-docs.py (comments and pages converted to Markdown, code left out, release notes drawn from " +
        "their tags); the licence's text is in the pack (licenses/openjdk.md), provided without warranty. Maven documentation: © The Apache Software " +
        "Foundation, Apache License 2.0 (github.com/apache/maven-site). Java and OpenJDK are trademarks of Oracle and/or its affiliates. " +
        "Not in this pack: Oracle's documentation and specifications, the JEP texts, and Gradle's manual.";
    protected override string Writer => "tools/java-docs.py --from <what --fetch wrote> --out";

    /// <summary>lang="java-api", "java-releases" (what each release added and removed), "java-tools" (the commands) or "maven".</summary>
    public override IReadOnlyList<(string Name, string Prefix)> Facets =>
        [("java-api", "api/"), ("java-releases", "releases/"), ("java-tools", "tools/"), ("maven", "maven/")];
}

/// <summary>
/// Web applications: MDN's reference of the web platform, and the documentation of the frameworks, runtimes, servers, data and
/// state libraries, component kits, build and test tools and charting libraries they are most built with, with OWASP's cheat
/// sheets, from openly licensed repositories. <c>tools/web-docs.py</c> fetches them and writes the work directory, with each
/// repository's commit as the provenance, and each one's licence file as a page (licenses/NAME.md). MDN's titles ("fetch()",
/// "Array.prototype.map()") and the code spans heading a section ("useState", "fs.readFile") are symbols; each source is a facet.
/// </summary>
public sealed class WebDocs : IndexedTexts
{
    public override string Name => "web";
    public override string RepoUrl => "https://github.com/mdn/content, https://github.com/reactjs/react.dev, https://github.com/Binchitects/farzan/blob/main/tools/web-docs.py";
    public override string License => "MIT AND ISC AND BSD-2-Clause AND Apache-2.0 AND CC-BY-4.0 AND CC-BY-SA-2.5 AND CC-BY-SA-4.0";
    public override string LicenseUrl => "https://github.com/mdn/content/blob/main/LICENSE.md";
    public override string Attribution =>
        "MDN Web Docs, by Mozilla Contributors, CC BY-SA 2.5 (https://creativecommons.org/licenses/by-sa/2.5/). OWASP Cheat Sheet Series, © OWASP Foundation, CC BY-SA 4.0. " +
        "CC BY 4.0: the React documentation (© Meta Platforms, Inc. and affiliates), Vue, the TypeScript website (© Microsoft), Express, webpack, the npm documentation and Drizzle. " +
        "Apache-2.0: Playwright (© Microsoft) and SWR (© Vercel). BSD-2-Clause: Yarn. ISC: D3 and Auth.js. " +
        "MIT: Next.js, Nuxt, Angular, Svelte, SvelteKit, Astro, React Router, Preact, Node.js, Deno, Bun, Fastify, NestJS, Hono, Koa, tRPC, GraphQL, Apollo Client, TypeORM, " +
        "Mongoose, Redux, Redux Toolkit, Zustand, Jotai, MobX, TanStack, React Hook Form, Zod, MUI, shadcn/ui, Radix, Chakra UI, Ant Design, Bootstrap, Sass, PostCSS, Vite, " +
        "Rollup, Vitest, Jest, Cypress, Testing Library, Storybook, ESLint, Prettier, Biome, pnpm, Turborepo, Nx, Better Auth, Chart.js, three.js and date-fns, © their authors. " +
        "Each source's licence and copyright notice is a page of this pack (licenses/); the pages were converted to plain Markdown by Farzan Arena's tools/web-docs.py, " +
        "and each links to its source.";
    protected override string Writer => "tools/web-docs.py --from <what --fetch wrote> --out";

    /// <summary>lang="mdn", "react", "nextjs", "vue", "nodejs", "typescript", "vite", "playwright" (and the others) keeps a search to that source.</summary>
    public override IReadOnlyList<(string Name, string Prefix)> Facets =>
        [.. new[] { "mdn", "react", "nextjs", "vue", "nuxt", "angular", "svelte", "sveltekit", "astro", "react-router", "preact", "typescript", "nodejs",
                    "deno", "bun", "express", "fastify", "nestjs", "hono", "koa", "trpc", "graphql", "apollo-client", "drizzle", "typeorm", "mongoose",
                    "redux-toolkit", "redux", "zustand", "jotai", "mobx", "tanstack-query", "tanstack-router", "tanstack-table", "tanstack-form", "swr",
                    "react-hook-form", "zod", "mui", "shadcn", "radix", "chakra", "antd", "bootstrap", "sass", "postcss", "vite", "webpack", "rollup",
                    "vitest", "jest", "playwright", "cypress", "testing-library", "storybook", "eslint", "prettier", "biome", "npm", "pnpm", "yarn",
                    "turborepo", "nx", "authjs", "better-auth", "d3", "chartjs", "threejs", "date-fns", "owasp" }.Select(f => (f, f + "/"))];
}

/// <summary>
/// Copyright law of the world, from official and openly licensed sources: international treaties, the EU's copyright acts and
/// Court of Justice judgments, the US Copyright Act, rules, Copyright Office practice and leading opinions, the copyright statutes
/// of the United Kingdom, Canada, Australia, Ireland, Japan, Germany, Spain and Switzerland, and SPDX's and Creative Commons'
/// licence texts. A page per article, section, case or licence, whose heading names the jurisdiction, the provision, the version
/// and the day it was retrieved, and says that it is legal information, not legal advice. <c>tools/law-texts.py</c> fetches the
/// sources and writes the work directory. Citations are symbols ("17 U.S.C. § 107", "CDPA s.30", "DSM art.17", "TRIPS art.13",
/// "510 U.S. 569", "C-5/08"); each jurisdiction is a facet.
/// </summary>
public sealed class LawTexts : IndexedTexts
{
    public override string Name => "law";
    public override string RepoUrl => "https://eur-lex.europa.eu, https://uscode.house.gov, https://www.copyright.gov, https://www.legislation.gov.uk";
    public override string License =>
        "LicenseRef-US-Government-Public-Domain AND LicenseRef-EU-Decision-2011-833 AND OGL-UK-3.0 AND CC-BY-4.0 AND CC0-1.0 AND LicenseRef-Official-Legal-Texts";
    public override string LicenseUrl => "https://eur-lex.europa.eu/content/legal-notice/legal-notice.html";
    public override string Attribution =>
        "Legal information, not legal advice: laws change; each page names its version and the day it was retrieved, and only the official publication is authentic. " +
        "European Union acts, the treaties published in the Official Journal and Court of Justice judgments: © European Union, https://eur-lex.europa.eu, " +
        "reused under Commission Decision 2011/833/EU; judgments: Court of Justice of the European Union. United States Code, Code of Federal Regulations, " +
        "Copyright Office Compendium and circulars, and Supreme Court opinions: works of the United States government (17 U.S.C. 105). Other US opinions: " +
        "the Caselaw Access Project, CC0. United Kingdom legislation: Crown copyright, under the Open Government Licence v3.0 (legislation.gov.uk). " +
        "Canada: the Copyright Act, from the Justice Laws website, reproduced under the Reproduction of Federal Law Order; not an official version. " +
        "Australia: the Copyright Act 1968, from the Federal Register of Legislation (https://www.legislation.gov.au), CC BY 4.0; reformatted. " +
        "Ireland: Copyright and Related Rights Act 2000 as enacted, © Government of Ireland, Oireachtas (Open Data) PSI Licence, CC BY 4.0. " +
        "Japan: the Copyright Act from e-Gov Laws and the Japanese Law Translation database (Ministry of Justice of Japan), Public Data License 1.0; " +
        "the translation is not official. Germany: Urheberrechtsgesetz, an official work (UrhG § 5), gesetze-im-internet.de. Spain: source of the data: " +
        "Agencia Estatal Boletín Oficial del Estado (https://www.boe.es); consolidated text for information only. Switzerland: Copyright Act, Fedlex; " +
        "official texts are not protected (CopA art. 5); the English version has no legal force. SPDX License List: © SPDX contributors, CC0 for the list, " +
        "each licence's text its author's. Creative Commons legal code: CC0; Creative Commons FAQ: CC BY 4.0. The summaries of the Berne, Rome, Beijing and " +
        "Universal Copyright Conventions were written for this pack and are not their texts.";
    protected override string Writer => "tools/law-texts.py --from <what --fetch wrote> --out";

    /// <summary>lang="law-us", "law-uk", "law-eu", "law-jp" (and the others) keeps a search to that jurisdiction; "law-intl" to the
    /// treaties, "law-us-cases" and "law-eu-cases" to judgments, "law-licences" to licence texts.</summary>
    public override IReadOnlyList<(string Name, string Prefix)> Facets =>
    [
        .. new[] { "intl", "us", "eu", "uk", "ca", "au", "ie", "jp", "de", "es", "ch", "licences" }.Select(f => ($"law-{f}", f + "/")),
        ("law-us-cases", "us/cases/"), ("law-eu-cases", "eu/cases/"),
    ];
}

/// <summary>
/// Software quality assurance and testing, security testing included, from openly licensed sources: unit, functional,
/// performance and accessibility test tools (pytest, Jest, Vitest, JUnit, TestNG, Mockito, xUnit.net, NUnit, GoogleTest,
/// Playwright, Cypress, Selenium, WebDriver, Appium, REST Assured, JMeter, Locust, WCAG, axe-core), testing your own software's
/// security (OWASP MASTG, MASVS and MASWE, ZAP, Trivy, AFL++, libFuzzer, Google's fuzzing guides, OSS-Fuzz, NIST SP 800-115,
/// 800-218, 800-218A and IR 8397), test practice (NIST SP 800-142 and 500-235, Wikipedia) and the testing standards of ISO's
/// catalogue, without their texts. The security pack's OWASP guides, CWE and CAPEC are not repeated. Not taken for their terms:
/// ISTQB's syllabi, OSSTMM, PTES. <c>tools/qa-docs.py</c> fetches the sources and writes the work directory, with their release
/// tags and commits as the provenance. A page's heading names its tool, release and area; API names ("test.each", "cy.get",
/// "Page.goto"), rule and test ids ("color-contrast", "MASTG-TEST-0001"), criteria ("SC 1.4.3") and standards are symbols; each
/// area and each tool is a facet.
/// </summary>
public sealed class QaTexts : IndexedTexts
{
    public override string Name => "qa";
    public override string RepoUrl => "https://playwright.dev/, https://docs.pytest.org/, https://mas.owasp.org/, https://www.w3.org/WAI/, https://nvlpubs.nist.gov/";
    public override string License =>
        "MIT AND Apache-2.0 AND BSD-3-Clause AND EPL-2.0 AND MPL-2.0 AND AGPL-3.0-or-later AND Apache-2.0 WITH LLVM-exception AND CC-BY-SA-4.0 " +
        "AND W3C-20150513 AND LicenseRef-W3C-Document-2023 AND LicenseRef-US-Government-Public-Domain AND ODC-By-1.0";
    public override string LicenseUrl => "https://spdx.org/licenses/";
    public override string Attribution =>
        "pytest, Jest, Vitest, Mockito, NUnit, Cypress, Locust and ZAP documentation: © their authors, MIT. Playwright (© Microsoft), Selenium, Appium, " +
        "REST Assured, Apache JMeter, TestNG, xUnit.net, Trivy, Google's fuzzing guides and OSS-Fuzz: © their authors, Apache-2.0. GoogleTest: © Google, " +
        "BSD-3-Clause. JUnit's user guide: © the JUnit team, EPL-2.0. axe-core: © Deque Systems, MPL-2.0. AFL++ documentation: © the AFL++ project, " +
        "AGPL-3.0-or-later, its pages shared under that licence. libFuzzer: © the LLVM project, Apache-2.0 WITH LLVM-exception. OWASP MASTG, MASVS and " +
        "MASWE: © the OWASP Foundation, CC BY-SA 4.0; this pack's pages of them are shared alike. Wikipedia's articles: by their contributors, " +
        "CC BY-SA 4.0, each linking to the revision used; shared alike. W3C WebDriver: © W3C, the W3C Software and Document License. WCAG and its " +
        "Understanding and Techniques documents: Copyright © World Wide Web Consortium, W3C Document License " +
        "(https://www.w3.org/copyright/document-license-2023/), their words unchanged, turned into text; the generated lists of associated techniques " +
        "and the figures are not copied. NIST SP 800-115, 800-218, 800-218A, 800-142, " +
        "500-235 and IR 8397: works of the United States government (17 U.S.C. 105). The standards' catalogue: ISO Open Data, © ISO, ODC-By 1.0; the " +
        "standards' own texts (ISO/IEC/IEEE 29119 and the others) are sold and not in this pack. Pages were converted to Markdown by Farzan Arena's " +
        "tools/qa-docs.py; each names its source, and the licence files of the repositories are under licenses/. Provided without warranty. " +
        "Names of products are their owners' trademarks.";
    protected override string Writer => "tools/qa-docs.py --from <what --fetch wrote> --out";

    static readonly (string Area, string[] Tools)[] Areas =
    [
        ("unit", ["pytest", "jest", "vitest", "junit", "testng", "mockito", "xunit", "nunit", "googletest"]),
        ("functional", ["playwright", "cypress", "selenium", "webdriver", "appium", "rest-assured"]),
        ("performance", ["jmeter", "locust"]),
        ("accessibility", ["wcag", "axe-core"]),
        ("security", ["mastg", "masvs", "maswe", "zap", "trivy", "aflplusplus", "libfuzzer", "google-fuzzing", "oss-fuzz", "nist"]),
        ("practice", ["wikipedia", "nist"]),
        ("standards", ["iso"]),
    ];

    /// <summary>lang="qa-unit", "qa-security", "qa-accessibility" (and the other areas) keeps a search to that area;
    /// "qa-playwright", "qa-pytest", "qa-wcag" (and the other tools) to that tool. "qa-nist" is NIST's security publications,
    /// "qa-nist-practice" its testing-practice ones.</summary>
    public override IReadOnlyList<(string Name, string Prefix)> Facets =>
    [
        .. Areas.Select(a => ($"qa-{a.Area}", $"{a.Area}/")),
        .. Areas.SelectMany(a => a.Tools.Select(t => (a.Area == "practice" && t == "nist" ? "qa-nist-practice" : $"qa-{t}", $"{a.Area}/{t}/"))),
    ];
}

/// <summary>
/// Digital forensics and incident response, from hardware and network devices to operating systems, software, logs and the open
/// tools, from openly licensed sources: NIST's forensic and incident-response publications, RFCs on evidence, syslog, time and flow
/// export, ForensicsWiki, ForensicArtifacts, libyal's format specifications, the Linux kernel's file-system documentation, the Linux
/// Audit and systemd documentation, Sysinternals, OSSEM's event dictionaries, Android, iOS and macOS artifact parsers' descriptions,
/// cloud audit-log schemas, web-server, SQL Server and malware-analysis documentation, Sigma's rules, MITRE ATT&amp;CK, D3FEND and CAR,
/// Zeek, Suricata, Wireshark, Plaso, Timesketch, GRR, Velociraptor's artifacts, osquery, The Sleuth Kit, Autopsy, bulk_extractor and the
/// memory-acquisition tools, and guides written for the pack for each vendor's devices (Cisco, MikroTik, HPE and Aruba, Juniper,
/// Fortinet, Palo Alto, Ubiquiti, BMCs), acquisition, Windows, Linux and macOS and log analysis. Not taken: ISO/IEC 27037 and the other
/// sold standards, SWGDE and ACPO guides, vendors' manuals, Volatility 3's and Velociraptor's documentation, Elastic's rules; each is a
/// link in <c>methods/links</c>. <c>tools/forensics-docs.py</c> fetches the sources and writes the work directory, with their commits
/// and release tags as the provenance. A page's heading names its source, release and area; event ids ("4688"), ATT&amp;CK ids
/// ("T1059.001"), Sigma rule titles and ids, artifact names ("WindowsPrefetchFiles"), osquery tables, RFCs and NIST publications are
/// symbols; each area and each source is a facet.
/// </summary>
public sealed class ForensicsTexts : IndexedTexts
{
    public override string Name => "forensics";
    public override string RepoUrl => "https://github.com/ForensicArtifacts/artifacts, https://forensics.wiki/, https://github.com/SigmaHQ/sigma, https://attack.mitre.org/, https://nvlpubs.nist.gov/";
    public override string License =>
        "LicenseRef-US-Government-Public-Domain AND Apache-2.0 AND MIT AND BSD-2-Clause AND BSD-3-Clause AND GPL-2.0-only AND GPL-2.0-or-later AND GPL-3.0-only " +
        "AND LGPL-2.1-or-later AND AGPL-3.0-only AND CC-BY-4.0 AND CC-BY-SA-2.5 AND CC-BY-SA-4.0 AND CC0-1.0 AND GFDL-1.3-or-later AND CPL-1.0 AND IPL-1.0 " +
        "AND LicenseRef-DRL-1.1 AND LicenseRef-MITRE-ATTACK AND LicenseRef-IETF-Trust AND AGPL-3.0-only OR LicenseRef-Farzan-Commercial";
    public override string LicenseUrl => "https://spdx.org/licenses/";
    public override string Attribution =>
        "NIST publications (SP 800-86, 800-101r1, 800-61r3, 800-92, 800-72, 800-147, 800-193, 800-82r3, IR 8387, IR 8428), the National Institute of Justice's guides and CISA's alerts: " +
        "works of the United States government (17 U.S.C. 105). RFCs: © the IETF Trust and the persons identified as the authors, reproduced under the IETF Trust Legal Provisions. " +
        "ForensicsWiki: by its contributors, CC BY-SA 2.5, shared alike. ForensicArtifacts: © the ForensicArtifacts authors, Apache-2.0. libyal's format specifications (dtformats, libfsntfs, " +
        "libevtx, libregf and the others): © Joachim Metz, GNU Free Documentation License 1.3 or later, each document carrying the licence's text. Sigma's specification: public domain; " +
        "Sigma's rules: © the Sigma project and each rule's author, Detection Rule License 1.1. MITRE ATT&CK®, D3FEND and CAR: © The MITRE Corporation, reproduced under MITRE's licence " +
        "(a non-exclusive, royalty-free licence on condition that MITRE's copyright notice and licence are reproduced); D3FEND is MIT, CAR Apache-2.0. OSSEM and its data dictionaries: © Roberto " +
        "Rodriguez and the OSSEM authors, MIT. Yamato Security's EnableWindowsLogSettings: GPL-3.0. ALEAPP, iLEAPP, mac_apt: MIT. Microsoft's Sysinternals, SQL Server, Entra and " +
        "Microsoft 365 Management Activity API documentation: © Microsoft, CC BY 4.0 (MIT for Entra's). Google's Cloud Audit Logs messages: Apache-2.0. Zeek's scripts: BSD-3-Clause, its " +
        "documentation CC BY 4.0. Suricata: GPL-2.0, © the OISF. Wireshark: GPL-2.0-or-later. Splunk Security Content: Apache-2.0. Plaso, Timesketch, GRR: Apache-2.0. Velociraptor's artifacts: AGPL-3.0, " +
        "pages shared under that licence. osquery: Apache-2.0. The Sleuth Kit: IBM Public License 1.0, CPL 1.0, GPL and others (the notice files are under licenses/). Autopsy: Apache-2.0. " +
        "bulk_extractor: MIT. YARA: BSD-3-Clause. capa and FLOSS: Apache-2.0. oletools: BSD-2-Clause. MemProcFS: AGPL-3.0. LiME: GPL-2.0. AVML: MIT. WinPmem: Apache-2.0. nginx: BSD-2-Clause. " +
        "Apache HTTP Server: Apache-2.0. Linux kernel documentation, Linux Audit's manual pages, CHIPSEC, flashrom, OpenOCD: GPL; systemd: LGPL-2.1-or-later; the Linux Audit specifications: CC BY 4.0. " +
        "ntc-templates: Apache-2.0. DMTF Redfish schemas: BSD-3-Clause. pan.dev: MIT. The NSA's Hardware and Firmware Security Guidance: CC0. UEFITool: BSD-2-Clause. binwalk: MIT. Wikipedia's " +
        "articles: by their contributors, CC BY-SA 4.0, each linking to the revision used; shared alike. The guides written for the pack are © Binchitects. Pages were converted to Markdown by " +
        "Farzan Arena's tools/forensics-docs.py; each names its source, and the licence files of the repositories are under licenses/. Provided without warranty; for lawful, defensive and " +
        "educational use. Names of products are their owners' trademarks.";
    protected override string Writer => "tools/forensics-docs.py --from <what --fetch wrote> --out";

    static readonly (string Area, string[] Sources)[] Areas =
    [
        ("methods", ["nist", "nij", "rfc", "cisa", "links"]),
        ("device", ["ntc-templates", "redfish", "pan-dev", "nsa-hardware", "chipsec", "flashrom", "openocd", "uefitool", "binwalk", "vendors"]),
        ("os", ["forensicswiki", "artifacts", "dtformats", "libyal", "linux", "audit", "systemd", "sysinternals", "ossem", "ossem-dd", "enablewinlog", "aleapp", "ileapp", "mac_apt",
                "o365-api", "entra-docs", "googleapis", "wikipedia", "guides"]),
        ("software", ["nginx", "httpd", "sql-docs", "yara", "capa", "floss", "oletools"]),
        ("detection", ["sigma", "sigma-specification", "attack", "d3fend", "car", "zeek", "zeek-docs", "suricata", "wireshark", "splunk", "guides"]),
        ("tools", ["plaso", "timesketch", "grr", "velociraptor", "osquery", "sleuthkit", "autopsy", "bulk_extractor", "memprocfs", "lime", "avml", "winpmem"]),
    ];

    /// <summary>lang="forensics-device", "forensics-os", "forensics-detection" (and the other areas) keeps a search to that area;
    /// "forensics-sigma", "forensics-attack", "forensics-zeek", "forensics-artifacts" (and the other sources) to that source.</summary>
    public override IReadOnlyList<(string Name, string Prefix)> Facets =>
    [
        .. Areas.Select(a => ($"forensics-{a.Area}", $"{a.Area}/")),
        .. Areas.SelectMany(a => a.Sources.Select(s => ($"forensics-{s}", $"{a.Area}/{s}/"))).DistinctBy(f => f.Item1),
    ];
}
