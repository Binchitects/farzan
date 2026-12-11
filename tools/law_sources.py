# SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
# Copyright (C) 2026 Binchitects
"""What tools/law-texts.py takes: each statute, treaty, case and licence list by its own identifier. A case or an EU
document carries a word its fetched text must hold, so a wrong identifier fails instead of packing another document."""

# CELEX number -> (short name, citation, symbol prefixes, True: take the newest consolidated version)
EU_ACTS = {
    "32001L0029": ("InfoSoc Directive", "Directive 2001/29/EC", ["InfoSoc"], True),
    "32019L0790": ("DSM Directive (Copyright in the Digital Single Market)", "Directive (EU) 2019/790", ["DSM", "CDSM"], True),
    "32006L0116": ("Term Directive", "Directive 2006/116/EC", ["Term Directive"], True),
    "32009L0024": ("Software Directive", "Directive 2009/24/EC", ["Software Directive"], False),
    "31996L0009": ("Database Directive", "Directive 96/9/EC", ["Database Directive"], True),
    "32006L0115": ("Rental and Lending Directive", "Directive 2006/115/EC", ["Rental Directive"], True),
    "31993L0083": ("Satellite and Cable Directive", "Council Directive 93/83/EEC", ["SatCab"], True),
    "32019L0789": ("Online SatCab Directive", "Directive (EU) 2019/789", ["Online SatCab"], True),
    "32004L0048": ("Enforcement Directive", "Directive 2004/48/EC", ["Enforcement Directive", "IPRED"], True),
    "32001L0084": ("Resale Right Directive", "Directive 2001/84/EC", ["Resale Right Directive"], True),
    "32012L0028": ("Orphan Works Directive", "Directive 2012/28/EU", ["Orphan Works Directive"], True),
    "32014L0026": ("Collective Management Directive", "Directive 2014/26/EU", ["CRM Directive"], True),
    "32017L1564": ("Marrakesh Directive", "Directive (EU) 2017/1564", ["Marrakesh Directive"], True),
    "32017R1128": ("Portability Regulation", "Regulation (EU) 2017/1128", ["Portability Regulation"], True),
}

# Treaties as the Official Journal of the European Union publishes them: CELEX -> (short name, long name, articles at least)
EU_TREATIES = {
    "21994A1223(17)": ("TRIPS", "Agreement on Trade-Related Aspects of Intellectual Property Rights (1994)", 73),
    "22000A0411(01)": ("WCT", "WIPO Copyright Treaty (Geneva, 1996)", 25),
    "22000A0411(02)": ("WPPT", "WIPO Performances and Phonograms Treaty (Geneva, 1996)", 33),
    "22018A0221(01)": ("Marrakesh Treaty", "Marrakesh Treaty to Facilitate Access to Published Works for Persons Who Are Blind, "
                       "Visually Impaired or Otherwise Print Disabled (2013)", 22),
}

# Court of Justice judgments: (case number, name as lawyers call it, a word of the judgment)
CJEU = [
    ("C-5/08", "Infopaq I", "Infopaq"), ("C-302/10", "Infopaq II (order)", "Infopaq", "CO"), ("C-306/05", "SGAE v Rafael Hoteles", "Rafael"),
    ("C-275/06", "Promusicae", "Promusicae"), ("C-479/04", "Laserdisken", "Laserdisken"), ("C-456/06", "Peek & Cloppenburg v Cassina", "Cassina"),
    ("C-393/09", "BSA (graphic user interface)", "Bezpe"), ("C-403/08", "Football Association Premier League v Murphy", "Murphy"),
    ("C-145/10", "Painer", "Painer"), ("C-604/10", "Football Dataco v Yahoo", "Dataco"), ("C-406/10", "SAS Institute v World Programming", "SAS Institute"),
    ("C-128/11", "UsedSoft v Oracle", "UsedSoft"), ("C-70/10", "Scarlet Extended v SABAM", "Scarlet"), ("C-360/10", "SABAM v Netlog", "Netlog"),
    ("C-461/10", "Bonnier Audio", "Bonnier"), ("C-135/10", "SCF v Del Corso", "Del Corso"), ("C-162/10", "Phonographic Performance (Ireland)", "Phonographic Performance"),
    ("C-277/10", "Luksan v van der Let", "Luksan"), ("C-5/11", "Donner", "Donner"), ("C-607/11", "ITV Broadcasting v TVCatchup", "TVCatchup"),
    ("C-466/12", "Svensson v Retriever", "Svensson"), ("C-351/12", "OSA", "OSA"), ("C-355/12", "Nintendo v PC Box", "Nintendo"),
    ("C-314/12", "UPC Telekabel Wien", "Telekabel"), ("C-435/12", "ACI Adam", "ACI Adam"), ("C-360/13", "PRCA v NLA (Meltwater)", "Public Relations Consultants"),
    ("C-117/13", "TU Darmstadt v Eugen Ulmer", "Ulmer"), ("C-201/13", "Deckmyn v Vandersteen (parody)", "Deckmyn"), ("C-30/14", "Ryanair v PR Aviation", "Ryanair"),
    ("C-419/13", "Art & Allposters v Pictoright", "Allposters"), ("C-441/13", "Hejduk", "Hejduk"), ("C-463/12", "Copydan Bandkopi", "Copydan"),
    ("C-516/13", "Dimensione Direct Sales v Knoll", "Knoll"), ("C-279/13", "C More Entertainment v Sandberg", "More Entertainment"),
    ("C-325/14", "SBS Belgium v SABAM", "SBS Belgium"), ("C-117/15", "Reha Training v GEMA", "Reha"), ("C-160/15", "GS Media v Sanoma", "GS Media"),
    ("C-174/15", "Vereniging Openbare Bibliotheken (e-lending)", "Openbare Bibliotheken"), ("C-484/14", "Mc Fadden v Sony", "Fadden"),
    ("C-166/15", "Ranks and Vasiļevičs", "Ranks"), ("C-527/15", "Stichting Brein v Wullems (Filmspeler)", "Wullems"),
    ("C-610/15", "Stichting Brein v Ziggo (The Pirate Bay)", "Ziggo"), ("C-367/15", "OTK v SFP", "Stowarzyszenie"),
    ("C-265/16", "VCAST v RTI", "VCAST"), ("C-161/17", "Land Nordrhein-Westfalen v Renckhoff (Córdoba)", "Renckhoff"),
    ("C-310/17", "Levola Hengelo v Smilde Foods", "Levola"), ("C-476/17", "Pelham v Hütter (Metall auf Metall)", "Pelham"),
    ("C-469/17", "Funke Medien v Germany (Afghanistan Papiere)", "Funke Medien"), ("C-516/17", "Spiegel Online v Beck", "Spiegel Online"),
    ("C-683/17", "Cofemel v G-Star Raw", "Cofemel"), ("C-263/18", "NUV v Tom Kabinet", "Tom Kabinet"), ("C-18/18", "Glawischnig-Piesczek v Facebook", "Glawischnig"),
    ("C-833/18", "Brompton Bicycle v Chedech", "Brompton"), ("C-753/18", "STIM and SAMI v Fleetmanager", "Fleetmanager"),
    ("C-264/19", "Constantin Film v YouTube", "Constantin"), ("C-392/19", "VG Bild-Kunst v SPK (framing)", "Preußischer Kulturbesitz"),
    ("C-762/19", "CV-Online Latvia v Melons", "Melons"), ("C-597/19", "Mircom v Telenet", "Mircom"),
    ("C-682/18", "YouTube and Cyando", "Cyando"), ("C-401/19", "Poland v Parliament and Council (DSM art. 17)", "Republic of Poland"),
    ("C-410/19", "Software Incubator v Computer Associates", "Software Incubator"), ("C-13/20", "Top System v Belgian State", "Top System"),
    ("C-433/20", "Austro-Mechana v Strato (private copying and cloud)", "Strato"), ("C-775/21", "Blue Air Aviation", "Blue Air"),
    ("C-628/21", "TB v Castorama Polska", "Castorama"), ("C-227/23", "Kwantum v Vitra", "Kwantum"),
]

# US opinions in the Caselaw Access Project's bulk files (CC0): (reporter, volume, first page, a word of the case name)
CAP = [
    ("us", 101, 99, "Baker"), ("us", 111, 53, "Sarony"), ("us", 188, 239, "Bleistein"), ("us", 207, 284, "American Tobacco"), ("us", 210, 339, "Bobbs"),
    ("us", 209, 1, "White-Smith"), ("us", 222, 55, "Kalem"), ("us", 248, 215, "International News"), ("us", 283, 191, "Buck"),
    ("us", 286, 123, "Fox Film"), ("us", 309, 390, "Sheldon"), ("us", 344, 228, "Woolworth"), ("us", 347, 201, "Mazer"),
    ("us", 392, 390, "Fortnightly"), ("us", 412, 546, "Goldstein"), ("us", 415, 394, "Teleprompter"), ("us", 422, 151, "Twentieth Century"),
    ("us", 464, 417, "Sony"), ("us", 471, 539, "Harper"), ("us", 469, 153, "Mills"), ("us", 473, 207, "Dowling"), ("us", 490, 730, "Reid"), ("us", 495, 207, "Abend"),
    ("us", 499, 340, "Feist"), ("us", 510, 517, "Fogerty"), ("us", 510, 569, "Acuff"), ("us", 523, 135, "King"), ("us", 523, 340, "Feltner"),
    ("us", 533, 483, "Tasini"), ("us", 537, 186, "Eldred"), ("us", 539, 23, "Dastar"), ("us", 545, 913, "Grokster"),
    ("us", 559, 154, "Muchnick"), ("us", 565, 302, "Golan"), ("us", 568, 519, "Kirtsaeng"), ("us", 572, 663, "Petrella"),
    
    ("f2d", 45, 119, "Nichols"), ("f2d", 81, 49, "Sheldon"), ("f2d", 154, 464, "Arnstein"), ("f2d", 191, 99, "Alfred Bell"),
    ("f2d", 562, 1157, "Krofft"), ("f2d", 714, 1240, "Franklin"), ("f2d", 797, 1222, "Whelan"), ("f2d", 982, 693, "Altai"),
    ("f2d", 977, 1510, "Accolade"), ("f2d", 991, 511, "Peak"), ("f2d", 536, 486, "Batlin"),
    ("f3d", 49, 807, "Borland"), ("f3d", 60, 913, "Texaco"), ("f3d", 86, 1447, "ProCD"), ("f3d", 109, 1394, "Penguin"),
    ("f3d", 150, 132, "Carol Publishing"), ("f3d", 203, 596, "Connectix"), ("f3d", 239, 1004, "Napster"), ("f3d", 268, 1257, "Houghton"),
    ("f3d", 273, 429, "Corley"), ("f3d", 336, 811, "Arriba"), ("f3d", 448, 605, "Bill Graham"), ("f3d", 381, 1178, "Chamberlain"),
    ("f3d", 387, 522, "Lexmark"), ("f3d", 467, 244, "Blanch"), ("f3d", 508, 1146, "Amazon"), ("f3d", 536, 121, "Cartoon Network"),
    ("f3d", 621, 1102, "Vernor"), ("f3d", 676, 19, "Viacom"), ("f3d", 714, 694, "Cariou"), ("f3d", 755, 87, "HathiTrust"),
    ("f3d", 756, 73, "Swatch"), ("f3d", 766, 756, "Kienitz"), ("f3d", 804, 202, "Google"),
]
# The Reporters' file holds the page and an index of the case on it.
CAP_MUST = 60  # at least this many of the list must be fetched and matched

# Supreme Court slip opinions after the bulk files' end: (docket, URL, short name, date, a word of the opinion)
SCOTUS = [
    ("17-571", "https://www.supremecourt.gov/opinions/18pdf/17-571_e29f.pdf", "Fourth Estate v. Wall-Street.com", "2019-03-04", "Fourth Estate"),
    ("18-877", "https://www.supremecourt.gov/opinions/19pdf/18-877_dc8f.pdf", "Allen v. Cooper", "2020-03-23", "Allen"),
    ("18-956", "https://www.supremecourt.gov/opinions/20pdf/18-956_d18f.pdf", "Google v. Oracle", "2021-04-05", "Oracle"),
    ("20-915", "https://www.supremecourt.gov/opinions/21pdf/595us2r11_4f14.pdf", "Unicolors v. H&M", "2022-02-24", "Unicolors"),
    ("21-869", "https://www.supremecourt.gov/opinions/22pdf/21-869_87ad.pdf", "Andy Warhol Foundation v. Goldsmith", "2023-05-18", "Goldsmith"),
    ("22-1078", "https://www.supremecourt.gov/opinions/23pdf/601us2r19_jifl.pdf", "Warner Chappell Music v. Nealy", "2024-05-09", "Nealy"),
]

# UK legislation (legislation.gov.uk's revised text): path -> (short name, year)
UK = {
    "ukpga/1988/48": ("CDPA", "Copyright, Designs and Patents Act 1988"),
    "uksi/1997/3032": ("Database Regulations", "Copyright and Rights in Databases Regulations 1997"),
    "uksi/2006/346": ("Resale Right Regulations", "Artist's Resale Right Regulations 2006"),
    "uksi/2016/221": ("CRM Regulations", "Collective Management of Copyright (EU Directive) Regulations 2016"),
}

CC_LICENCES = ["by/4.0", "by-sa/4.0", "by-nc/4.0", "by-nd/4.0", "by-nc-sa/4.0", "by-nc-nd/4.0", "by/3.0", "by-sa/3.0"]
