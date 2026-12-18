// Checks MCHubFilter's movement scaling on both report layouts it may meet. build.ps1 runs it before every driver build.
#include "MCHubFilter.c"
#include <stdio.h>

static int failed;
static void Check(const char *what, int ok) { printf("%s  %s\n", ok ? "ok  " : "FAIL", what); failed |= !ok; }

static ULONG64 Field(LONG64 v, int bit, int bits) { return ((ULONG64)v & ((1ull << bits) - 1)) << bit; }
static LONG64 Get(const UCHAR *d, int bit, int bits) { ULONG64 v; LONG64 x; memcpy(&v, d, 8); x = (LONG64)((v >> bit) & ((1ull << bits) - 1)); return x >= 1ll << (bits - 1) ? x - (1ll << bits) : x; }

// One F1 report's data: all 12 buttons down, X, Y, and 0xAB 0xCD after them, so any spill shows.
static void Report(UCHAR *d, int xbit, int ybit, LONG64 x, LONG64 y)
{
    ULONG64 v = 0xFFF | Field(x, xbit, 16) | Field(y, ybit, 16) | Field(0xCDAB, ybit + 16, 16); memcpy(d, &v, 8);
}

static void Layout(const char *name, int xbit, int ybit)
{
    CTX c = { 0 }; UCHAR d[8]; char what[120]; ULONG64 v;
    c.bits = 16; c.xbit = (UCHAR)xbit; c.ybit = (UCHAR)ybit; c.scale = 500; // half
    Report(d, xbit, ybit, -10, 7); Scale(&c, d, c.xbit, &c.restX); Scale(&c, d, c.ybit, &c.restY);
    memcpy(&v, d, 8);
    sprintf_s(what, sizeof what, "%s: half speed gives -5, 3", name); Check(what, Get(d, xbit, 16) == -5 && Get(d, ybit, 16) == 3);
    sprintf_s(what, sizeof what, "%s: buttons and the bytes after Y are untouched", name); Check(what, (v & 0xFFF) == 0xFFF && Get(d, ybit + 16, 16) == 0xCDAB - 0x10000);
    Report(d, xbit, ybit, -10, 7); Scale(&c, d, c.xbit, &c.restX); Scale(&c, d, c.ybit, &c.restY);
    sprintf_s(what, sizeof what, "%s: the half count left over comes in the next report", name); Check(what, Get(d, ybit, 16) == 4);
    c.scale = 20000; c.restX = c.restY = 0; Report(d, xbit, ybit, 2000, -2000); Scale(&c, d, c.xbit, &c.restX); Scale(&c, d, c.ybit, &c.restY);
    sprintf_s(what, sizeof what, "%s: too fast is held at the field's limits", name); Check(what, Get(d, xbit, 16) == 32767 && Get(d, ybit, 16) == -32768);
}

int main(void)
{
    Layout("padded layout (X at bit 16)", 16, 32);
    Layout("packed layout (X at bit 12)", 12, 28);
    return failed;
}
