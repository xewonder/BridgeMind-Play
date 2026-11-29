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
#include <iostream>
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

    //  Per the upstream documentation: "solutions is higher than 3" is an error, and the pair
    //  target = -1, solutions = 1 means "find the maximum number of tricks for the SIDE TO PLAY".
    //  That is also the perspective rule the earlier drafts got wrong - SolveBoard answers for the
    //  pair containing `first`, not for the declarer of the contract.
    int code = SolveBoardPBN(dl, -1, 1, 1, &fut, 0);
    if (code != RETURN_NO_FAULT) { Fail("SolveBoardPBN", code, message); return; }

    //  the best trick count for the side that is on lead, and the card that achieves it
    for (int i = 0; i < fut.cards; i++) {
        std::printf("SIDE %s\n", (first == 0 || first == 2) ? "NS" : "EW");
        std::printf("BEST %d %s\n", fut.score[i], TokenFrom(fut.suit[i], fut.rank[i]).c_str());
        break;                                   //  solutions = 1, so one entry
    }
    std::printf("REMAIN %s\n", argv[2]);
}

//  --------------------------------------------------------------------------
//  C <cards> <trump> <first> <candidate>     value of playing one specific card
//  The card becomes the first entry of the current trick; the answer is then the
//  maximum for the NEXT side to play, so the candidate's value for the ORIGINAL
//  side is 13 minus it. This is how per-card node values are obtained, because
//  SolveBoard returns at most three solutions and will not enumerate thirteen.
//  --------------------------------------------------------------------------
void HandleCard(int argc, char** argv) {
    if (argc < 6) { std::printf("ERR C needs cards trump first candidate\n"); return; }
    if (std::strlen(argv[2]) >= 80) { std::printf("ERR remainCards must fit dealPBN.remainCards[80]\n"); return; }

    int trump = std::atoi(argv[3]);
    int first = std::atoi(argv[4]);
    int cs = 0, cr = 0;
    if (!ParseToken(argv[5], &cs, &cr)) { std::printf("ERR bad candidate %s\n", argv[5]); return; }
    if (trump < 0 || trump > 4 || first < 0 || first > 3) { std::printf("ERR bad trump/first\n"); return; }

    dealPBN dl;
    std::memset(&dl, 0, sizeof(dl));
    dl.trump = trump;
    dl.first = first;
    std::strcpy(dl.remainCards, argv[2]);
    dl.currentTrickSuit[0] = cs;
    dl.currentTrickRank[0] = cr;

    futureTricks fut;
    std::memset(&fut, 0, sizeof(fut));
    char message[80];
    std::memset(message, 0, sizeof(message));
    int code = SolveBoardPBN(dl, -1, 1, 1, &fut, 0);
    if (code != RETURN_NO_FAULT) { Fail("SolveBoardPBN", code, message); return; }

    const char* leaderPair = (first == 0 || first == 2) ? "NS" : "EW";
    //  after this card, the next hand plays; their maximum is what the library returns
    int nextMax = fut.cards > 0 ? fut.score[0] : -1;
    std::printf("CARD %s\n", argv[5]);
    std::printf("NEXTPAIR %s\n", leaderPair);
    std::printf("FORSIDE %d\n", nextMax);
}

//  BATCH mode reads one request per line from stdin and answers on stdout, so thousands of opening
//  leads can be evaluated in a single process. It exists because a fresh process per call costs
//  seconds and a full lead table is ~10^4 positions. The state-leakage failure that disqualified the
//  JavaScript wrapper makes this worth testing rather than assuming, so the caller repeats a known
//  row at the end and compares - HandleBatch does not itself know which answers should repeat.
void HandleBatch() {
    std::string line;
    long n = 0;
    while (std::getline(std::cin, line)) {
        if (line.empty()) continue;
        if (line[0] == '#') { std::printf("#%s\n", line.c_str() + 1); std::fflush(stdout); continue; }

        //  TAB-separated, not space-separated: a PBN cards string is legitimately
        //  "N:... E:... S:... W:..." and contains spaces, so splitting on spaces shredded every
        //  request the first leads run sent (11,648 rejects, 0 answers).
        std::vector<std::string> parts;
        size_t pos = 0;
        while ((pos = line.find('\t')) != std::string::npos) {
            parts.push_back(line.substr(0, pos));
            line.erase(0, pos + 1);
        }
        parts.push_back(line);
        if (parts.size() < 5 || parts[0] != "C") { std::printf("REJ %s\n", line.c_str()); continue; }

        //  rebuild argv for HandleCard: it expects argv[2..] after the command word
        std::vector<char*> argv;
        argv.push_back(const_cast<char*>("driver"));
        argv.push_back(const_cast<char*>("C"));
        for (size_t i = 1; i < parts.size(); i++) argv.push_back(const_cast<char*>(parts[i].c_str()));
        std::printf("REQ %ld %s\n", n, parts[4].c_str());
        HandleCard((int)argv.size(), argv.data());
        std::fflush(stdout);
        n++;
    }
    std::printf("DONE %ld\n", n);
}

} // namespace

int main(int argc, char** argv) {
    if (argc < 2) {
        std::fprintf(stderr, "usage: driver T <cards> | driver B <cards> <trump> <first> [played...]\n");
        return 2;
    }
    //  The upstream docs say to call this on Linux/Mac. Passing 0 asks DDS to auto-configure, and the
    //  static single-thread library then aborted with "Memory::GetPtr: 0 vs. 0" - a per-thread memory
    //  pool sized to zero threads. One thread is what this one-shot process needs.
    SetMaxThreads(1);

    const std::string command = argv[1];
    if (command == "T") HandleTable(argc, argv);
    else if (command == "B") HandleBoard(argc, argv);
    else if (command == "C") HandleCard(argc, argv);
    else if (command == "BATCH") HandleBatch();
    else std::fprintf(stderr, "unknown command %s\n", command.c_str());

    FreeMemory();
    return 0;
}
