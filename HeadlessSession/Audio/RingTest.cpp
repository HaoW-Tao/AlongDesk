#include "SourceRing.hpp"
#include <cassert>
#include <cstdio>
#include <memory>
#include <limits>
using namespace along_audio;
int main() {
    auto ring = std::make_unique<SourceRing>();
    Chunk block{};
    float l[frames]{}, r[frames]{};
    for (unsigned k=0; k<frames; ++k) {
        l[k]=float(k) / frames; r[k]=-l[k];
    }
    assert(!validKey(L"foo") && !validKey(L"0123456789012345678901234567890z"));
    assert(validKey(L"0102030405060708090a0b0c0d0e0f00"));
    ring->written = ring->consumed = std::numeric_limits<unsigned>::max() - 8;
    assert(ring->push(l,r,frames));
    assert(ring->pop(block,false)==frames);
    for(unsigned i=0;i<frames;i++) {
        assert(block[i*2]==l[i] && block[i*2+1]==r[i]);
    }
    assert(!ring->pop(block,false));
    assert(ring->push(l,r,20));
    assert(!ring->pop(block,false) && ring->pop(block,true)==20);
    while (ring->push(l,r,frames)) {}
    assert(ring->dropped==1 && ring->available() <= SourceRing::capacity);
    assert(ring->pop(block,false)==frames && ring->push(l,r,frames));
    puts("Relay queue checks passed. No endpoint or service access.");
}
