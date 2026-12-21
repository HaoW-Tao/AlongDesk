// Compile-only assertions. No Windows or GPU dependencies.
#include "../native/CapturePolicy.hpp"
using enum AfterFailure;

constexpr bool threeFailures(int requested, AfterFailure expected) {
    DuplicationPolicy policy;
    return policy.failure(requested,false,true)==Retry &&
           policy.failure(requested,false,true)==Retry &&
           policy.failure(requested,false,true)==expected;
}

constexpr bool recover() {
    DuplicationPolicy policy;
    policy.failure(0,false,true);
    policy.failure(0,false,true);
    return policy.failure(0,true,true)==Retry && policy.failures==1 &&
           policy.failure(0,false,true)==Retry && policy.failure(0,false,true)==TryWgc;
}

static_assert(threeFailures(0,TryWgc));
static_assert(threeFailures(1,Stop));
static_assert(recover());
static_assert(DuplicationPolicy{}.failure(0,false,false)==Stop);
static_assert(DuplicationPolicy{}.failure(1,true,false)==Stop);
static_assert(DuplicationPolicy{}.failure(2,false,true)==Stop);
