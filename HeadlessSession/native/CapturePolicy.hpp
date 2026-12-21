#pragma once

enum class AfterFailure { Retry, TryWgc, Stop };
struct DuplicationPolicy {
    int failures=0;
    constexpr AfterFailure failure(int requested,bool published,bool deviceHealthy) {
        failures=published?1:failures+1;
        if(!deviceHealthy || requested==2)return AfterFailure::Stop;
        if(failures<3)return AfterFailure::Retry;
        return requested==0?AfterFailure::TryWgc:AfterFailure::Stop;
    }
};
