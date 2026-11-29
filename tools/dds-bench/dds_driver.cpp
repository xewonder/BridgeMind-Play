//  Minimal PBN driver for the pinned upstream DDS library (dds-bridge/dds @ v2.9.0,
//  commit 8d75755c8df81999557758c9757514edb94017bc).
//
//  Written against the ACTUAL headers, not remembered ones. Verified against the pinned tree:
//    include/dll.h           lowercase - Linux is case-sensitive, and "Portab.h" does not exist
//    ddTableDealPBN          { char cards[80]; }                      ONE string, not four hands
//    ddTableResults          { int resTable[DDS_STRAINS][DDS_HANDS]; }  [strain][declarer]
//    dealPBN                 { trump, first, currentTrickSuit[3],
//                              currentTrickRank[3], remainCards[80] }
//    futureTricks            { nodes, cards, suit[13], rank[13], equals[13], score[13] }
//    SolveBoardPBN(deal, target, solutions, mode, *futp, thrId)
//    CalcDDtablePBN(ddTableDealPBN, *ddTableResults)
//    RETURN_NO_FAULT == 1  (not 0),  DDS_HANDS 4, DDS_SUITS 4, DDS_STRAINS 5
//    hand encoding 0=NORTH 1=EAST 2=SOUTH 3=WEST; suit/strain index 0=S 1=H 2=D 3=C, 4 = NT
//
//  It is a test harness, not a wrapper library: one call per process, one line per answer, and every
//  answer carries the perspective it was computed in. A double-dummy number without its perspective is
//  exactly the defect that disqualified the previous tooling.
//
//  Build on Linux:
//    cd dds/src/Makefiles && make -f Makefile_linux_static
//    g++ -O2 -std=c++11 -I dds/include driver.cpp <libdds.a> -lpthread -o driver

#include <cstdio>
#include <cstdlib>
#include <cstring>
#include <string>
#include <vector>

#include "dll.h"

namespace {

const char* const kRankChars = "23456789TJQKA";   // index 0 == rank 2
const char* const kSuitChars = "SHDC";            // DDS suit index order

int RankIndexOf(char c) {
    for (int i = 0; i < 13; i++) if (kRankChars[i] == c) return i;
    return -1;
}
int SuitIndexOf(char c) {
    for (int i = 0; i < 4; i++) if (kSuitChars[i] == c) return i;
    return -1;
}

//  "AS" -> suit index 0, rank value 14
bool ParseToken(const std::string& token, int* suit, int* rank) {
    if (token.size() != 2) return false;
    int r = RankIndexOf(token[0]);
    int s = SuitIndexOf(token[1]);
    if (r < 0 || s < 0) return false;
    *suit = s;
    *rank = r + 2;                     // currentTrickRank wants 2..14
    return true;
}

std::string TokenFrom(int suit, int rank) {
    if (suit < 0 || suit > 3 || rank < 2 || rank > 14) return "??";
    std::string out;
    out += kRankChars[rank - 2];
    out += kSuitChars[suit];
    return out;
}

void Fail(const char* func, int code, const char* message) {
    std::printf("ERR %s code=%d message=%s\n", func, code, message && *message ? message : "(none)");
}

//  ------------------------------------------------------------------
//  T <N:... E:... S:... W:...>            full-board DD table
//  ------------------------------------------------------------------
void HandleTable(int argc, char** argv) {
    if (argc < 3) { std::printf("ERR T needs one PBN cards string\n"); return; }
    if (std::strlen(argv[2]) >= 80) { std::printf("ERR cards string must fit ddTableDealPBN.cards[80]\n"); return; }

    ddTableDealPBN deal;
    std::memset(&deal, 0, sizeof(deal));
    std::strcpy(deal.cards, argv[2]);

    ddTableResults res;
    std::memset(&res, 0, sizeof(res));

    char message[80];
    std::memset(message, 0, sizeof(message));
    int code = CalcDDtablePBN(deal, &res);
    if (code != RETURN_NO_FAULT) { Fail("CalcDDtablePBN", code, message); return; }

    //  echoed so a rejected string format is diagnosable from the CI artifact alone
    std::printf("CARDS %s\n", argv[2]);
    for (int strain = 0; strain < DDS_STRAINS; strain++) {
        std::printf("TABLE %d %d %d %d %d\n", strain,
                    res.resTable[strain][0], res.resTable[strain][1],
                    res.resTable[strain][2], res.resTable[strain][3]);
    }
}

//  ------------------------------------------------------------------
//  B <N:... E:... S:... W:...> <trump 0..4> <first 0..3> [played tokens...]
//  ------------------------------------------------------------------
void HandleBoard(int argc, char** argv) {
    if (argc < 5) {
        std::printf("ERR B needs cards trump first [played tokens]\n");
        return;
    }
    if (std::strlen(argv[2]) >= 80) { std::printf("ERR remainCards must fit dealPBN.remainCards[80]\n"); return; }

    int trump = std::atoi(argv[3]);
    int first = std::atoi(argv[4]);
    if (trump < 0 || trump > 4 || first < 0 || first > 3) { std::printf("ERR bad trump/first\n"); return; }

    //  at most three cards may already be on the table, and they belong to the hands AFTER `first`
    int played = argc - 5;
    if (played < 0 || played > 3) { std::printf("ERR a trick allows 0..3 already-played cards\n"); return; }

    dealPBN dl;
    std::memset(&dl, 0, sizeof(dl));
    dl.trump = trump;
    dl.first = first;
    std::strcpy(dl.remainCards, argv[2]);
    for (int i = 0; i < 3; i++) {
        dl.currentTrickSuit[i] = 0;
        dl.currentTrickRank[i] = 0;
    }
    for (int i = 0; i < played; i++) {
        int s = 0, r = 0;
        if (!ParseToken(argv[5 + i], &s, &r)) {
            std::printf("ERR bad played card %s\n", argv[5 + i]);
            return;
        }
        dl.currentTrickSuit[i] = s;
        dl.currentTrickRank[i] = r;
    }

    futureTricks fut;
    std::memset(&fut, 0, sizeof(fut));
    char message[80];
    std::memset(message, 0, sizeof(message));

    //  solutions must be at most 12: 13 returns RETURN_SOLNS_WRONG_HI (-9), which is what the first
    //  CI run reported as a solver failure when it was this program's own bug. mode 1 asks for the
    //  trick count of every playable card, so 12 covers a full opening lead as well.
    int code = SolveBoardPBN(dl, -1, 12, 1, &fut, 0);
    if (code != RETURN_NO_FAULT) { Fail("SolveBoardPBN", code, message); return; }

    std::printf("NODECARDS %d\n", fut.cards);
    for (int i = 0; i < fut.cards && i < 13; i++) {
        std::printf("NODE %d %s %d\n", i, TokenFrom(fut.suit[i], fut.rank[i]).c_str(), fut.score[i]);
    }
    std::printf("REMAIN %s\n", argv[2]);
}

} // namespace

int main(int argc, char** argv) {
    if (argc < 2) {
        std::fprintf(stderr, "usage: driver T <cards> | driver B <cards> <trump> <first> [played...]\n");
        return 2;
    }
    //  the upstream docs say this should always be called on Linux/Mac; 0 means auto-configure
    SetMaxThreads(0);

    const std::string command = argv[1];
    if (command == "T") HandleTable(argc, argv);
    else if (command == "B") HandleBoard(argc, argv);
    else std::fprintf(stderr, "unknown command %s\n", command.c_str());

    FreeMemory();
    return 0;
}
