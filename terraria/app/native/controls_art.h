// Pixel art of the touch buttons, drawn for this app. One letter per pixel, see icon_colour().
// Every icon is 14 x 14; ' ' is transparent.
static const char *const ICON_JUMP[14] = {
    "      kk      ",
    "     kwwk     ",
    "    kwwwwk    ",
    "   kwwwwwwk   ",
    "  kwwwwwwwwk  ",
    " kwwwwwwwwwwk ",
    " kkkkwwwwkkkk ",
    "    kwwwwk    ",
    "    kwwwwk    ",
    "    kWWWWk    ",
    "    kWWWWk    ",
    "    kWWWWk    ",
    "    kkkkkk    ",
    "              ",
};
static const char *const ICON_HOOK[14] = {
    "      kk      ",
    "     kbbk     ",
    "     kbBk     ",
    "      kk      ",
    "     ksSk     ",
    " kk  ksSk  kk ",
    "kssk ksSk ksSk",
    "ksskkksSkkkSSk",
    "kskk ksSk kkSk",
    "ksk  ksSk  kSk",
    "ksskkssSkkSSSk",
    " ksssssSSSSSk ",
    "  kkkssSSkkk  ",
    "     kkkk     ",
};
static const char *const ICON_RIDE[14] = {
    "   kkk  kkk   ",
    "  kyyk  kyyk  ",
    " kyykk  kkyyk ",
    " kykyk  kykyk ",
    " kyyk    kyyk ",
    " kyyk    kyyk ",
    " kyyk    kyyk ",
    " kykk    kkyk ",
    " kyyk    kyyk ",
    " kyyyk  kyyyk ",
    "  kyYykkyYyk  ",
    "  kkYYyyYYkk  ",
    "    kYYYYk    ",
    "     kkkk     ",
};
// Smart cursor: a circle, the game picks the block. By hand: a cross.
static const char *const ICON_SMART[14] = {
    "    kkkkkk    ",
    "  kkwwwwwwkk  ",
    " kwwwkkkkwwwk ",
    " kwwk    kwwk ",
    "kwwk      kwwk",
    "kwk   kk   kwk",
    "kwk  kwwk  kwk",
    "kwk  kwwk  kwk",
    "kwk   kk   kwk",
    "kwwk      kwwk",
    " kwwk    kwwk ",
    " kwwwkkkkwwwk ",
    "  kkwwwwwwkk  ",
    "    kkkkkk    ",
};
static const char *const ICON_BY_HAND[14] = {
    "     kkkk     ",
    "     kwwk     ",
    "     kwwk     ",
    "     kwwk     ",
    "     kkkk     ",
    "kkkkk    kkkkk",
    "kwwwk kk kwwwk",
    "kwwwk kk kwwwk",
    "kkkkk    kkkkk",
    "     kkkk     ",
    "     kwwk     ",
    "     kwwk     ",
    "     kwwk     ",
    "     kkkk     ",
};
static const char *const ICON_LOCK[14] = {
    "      kk      ",
    "      yy      ",
    "      yy      ",
    "   kkkyykkk   ",
    "  kyyykkyyyk  ",
    "  kyk    kyk  ",
    "kykyk rr kykyk",
    "kykyk rr kykyk",
    "  kyk    kyk  ",
    "  kyyykkyyyk  ",
    "   kkkyykkk   ",
    "      yy      ",
    "      yy      ",
    "      kk      ",
};
static const char *const ICON_HIT[14] = {
    "            kk",
    "          kkwk",
    "         kwWk ",
    "        kwWsk ",
    "       kwWsk  ",
    "      kwWsk   ",
    "     kwWsk    ",
    " kk kwWsk     ",
    " kyywWsk      ",
    "  kyysk       ",
    "  kbkyyk      ",
    " kbbkkk       ",
    "kBbk          ",
    "kkk           ",
};
static const char *const ICON_HEAL[14] = {
    "              ",
    "  kkk    kkk  ",
    " krrrk  krrrk ",
    "krwwrrkkrrrrrk",
    "krwrrrrrrrrrrk",
    "krrrrrrrrrrrrk",
    "krrrrrrrrrrrRk",
    " krrrrrrrrrRk ",
    "  krrrrrrrRk  ",
    "   krrrrrRk   ",
    "    krrrRk    ",
    "     krRk     ",
    "      kk      ",
    "              ",
};
static const char *const ICON_MANA[14] = {
    "      kk      ",
    "     kcck     ",
    "     kcck     ",
    "    kcwcck    ",
    " kkkkcwcckkkk ",
    "kccccwwcccccck",
    " kcccwccccCCk ",
    "  kccccccCCk  ",
    "   kcccccCk   ",
    "  kcccccccCk  ",
    "  kccckkCCCk  ",
    " kccck  kCCCk ",
    " kkkk    kkkk ",
    "              ",
};
static const char *const ICON_BUFF[14] = {
    "     kkkk     ",
    "     kbbk     ",
    "    kkkkkk    ",
    "     ksSk     ",
    "     ksSk     ",
    "    ksggSk    ",
    "   ksgggGSk   ",
    "  ksgwgggGSk  ",
    "  ksgwgggGSk  ",
    "  ksggggGGSk  ",
    "  ksggggGGSk  ",
    "   ksgGGGSk   ",
    "    kkkkkk    ",
    "              ",
};
static const char *const ICON_BAG[14] = {
    "              ",
    "  kkkkkkkkkk  ",
    " kobbbbbbbbok ",
    "kobbbbbbbbbbok",
    "kobbbbbbbbbbok",
    "koooooyyoooook",
    "kkkkkkyykkkkkk",
    "kobbbkyykbbbok",
    "kobbbbkkbbbbok",
    "kobbbbbbbbbbok",
    "koBBBBBBBBBBok",
    "koooooooooooOk",
    "kkkkkkkkkkkkkk",
    "              ",
};
static const char *const ICON_MAP[14] = {
    "              ",
    "kkk   kkk   kk",
    "kppkkkpppkkkpk",
    "kpppPPpppPPPpk",
    "kpggPPppcPPPpk",
    "kpgggPpccPrPpk",
    "kpggPPccpPPPpk",
    "kpppPcppgPPgpk",
    "kpppcPpgggPgpk",
    "kppcPPpggPPPpk",
    "kpppPPpppPPPpk",
    "kpkkkPpkkkPPpk",
    "kk   kkk   kkk",
    "              ",
};
static const char *const ICON_CLOSE[14] = {
    "              ",
    "  kk      kk  ",
    " kwwk    kwwk ",
    " kwwwk  kwwwk ",
    "  kwwwkkwwwk  ",
    "   kwwwwwwk   ",
    "    kwwwwk    ",
    "    kwwwwk    ",
    "   kwwwwwwk   ",
    "  kwwwkkwwwk  ",
    " kWWWk  kWWWk ",
    " kWWk    kWWk ",
    "  kk      kk  ",
    "              ",
};
static const char *const ICON_PREVIOUS[14] = {
    "              ",
    "        kk    ",
    "       kwwk   ",
    "      kwwwk   ",
    "     kwwwk    ",
    "    kwwwk     ",
    "   kwwwk      ",
    "   kWWWk      ",
    "    kWWWk     ",
    "     kWWWk    ",
    "      kWWWk   ",
    "       kWWk   ",
    "        kk    ",
    "              ",
};
static const char *const ICON_NEXT[14] = {
    "              ",
    "    kk        ",
    "   kwwk       ",
    "   kwwwk      ",
    "    kwwwk     ",
    "     kwwwk    ",
    "      kwwwk   ",
    "      kWWWk   ",
    "     kWWWk    ",
    "    kWWWk     ",
    "   kWWWk      ",
    "   kWWk       ",
    "    kk        ",
    "              ",
};
static const char *const ICON_PLUS[14] = {
    "              ",
    "     kkkk     ",
    "     kwwk     ",
    "     kwwk     ",
    "     kwwk     ",
    " kkkkkwwkkkkk ",
    " kwwwwwwwwwwk ",
    " kWWWWWWWWWWk ",
    " kkkkkWWkkkkk ",
    "     kWWk     ",
    "     kWWk     ",
    "     kWWk     ",
    "     kkkk     ",
    "              ",
};
static const char *const ICON_MINUS[14] = {
    "              ",
    "              ",
    "              ",
    "              ",
    "              ",
    " kkkkkkkkkkkk ",
    " kwwwwwwwwwwk ",
    " kWWWWWWWWWWk ",
    " kkkkkkkkkkkk ",
    "              ",
    "              ",
    "              ",
    "              ",
    "              ",
};

static const char *const ICON_KEYBOARD[14] = {
    "              ",
    "              ",
    " kkkkkkkkkkkk ",
    "kwwwwwwwwwwwwk",
    "kwkkwkkwkkwkwk",
    "kwwwwwwwwwwwwk",
    "kwkwkkwkkwkkwk",
    "kwwwwwwwwwwwwk",
    "kWkkWkkkkWkkWk",
    "kWWWWWWWWWWWWk",
    " kkkkkkkkkkkk ",
    "              ",
    "              ",
    "              ",
};

// 0xRRGGBB
static unsigned icon_colour(char c) {
    switch (c) {
        case 'k': return 0x14183A;   // outline
        case 'w': return 0xFFFFFF;
        case 'W': return 0xC8D0F0;
        case 's': return 0xD5DAE6;   // steel, glass
        case 'S': return 0x8C94AC;
        case 'b': return 0xB57A45;   // wood, rope
        case 'B': return 0x8A5930;
        case 'y': return 0xFFD84D;   // gold
        case 'Y': return 0xD9A02B;
        case 'o': return 0xE0B048;   // chest bands
        case 'O': return 0xB08028;
        case 'r': return 0xF0384A;
        case 'R': return 0xB01E34;
        case 'c': return 0x4C8DFF;
        case 'C': return 0x2C5CCB;
        case 'g': return 0x54C85A;
        case 'G': return 0x2F9142;
        case 'p': return 0xEAD9A8;   // paper
        case 'P': return 0xD2BC84;
    }
    return 0;
}
