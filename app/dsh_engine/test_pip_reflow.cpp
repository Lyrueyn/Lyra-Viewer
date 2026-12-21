// g++ -std=c++17 test_pip_reflow.cpp danmaku_lanes.cpp -o test_pip_reflow.exe
#include "danmaku_lanes.h"
#include <cassert>
#include <cstdio>
using namespace dmlanes;

static double measuredWidth=200;
static double measure(const wchar_t*) { return measuredWidth; }

int main() {
    DanmakuEngine engine;
    engine.SetMeasure(measure);
    engine.SetMetrics(40,52);
    std::vector<DmInput> input;
    for (int mode: {1,4,5,6,7}) input.push_back({0,mode,0xffffff,L"visible",200,40});
    input.push_back({4100,4,0xffffff,L"future",200,40});
    engine.SetDanmaku(input,1920,1080);
    engine.Tick(3000,1920,1080);
    const auto original=engine.Actives();
    assert(original.size()==5);
    auto progress=[](const Active& a,double w){return (a.x+a.W)/(w+a.W);};
    for (int i=0;i<8;++i) {
        measuredWidth=95;
        engine.SetMetrics(19,25);
        engine.Tick(3000,480,175);
        assert(engine.Actives().size()==original.size());
        for(size_t j=0;j<original.size();++j) {
            const auto& a=engine.Actives()[j];
            assert(a.H==19 && a.W==95 && a.y>=0 && a.y+a.H<=175);
            if(a.mode==4 || a.mode==5){
                assert(a.x==(480-95)*.5);
                assert(a.y==(a.mode==4?150:4));
            }else assert(std::abs(progress(a,480)-progress(original[j],1920))<1e-6);
        }
        engine.Tick(3000,480,122);
        for(const auto& a:engine.Actives()) assert(a.y>=0 && a.y+a.H<=122);
        measuredWidth=200;
        engine.SetMetrics(40,52);
        engine.Tick(3000,1920,1080);
        assert(engine.Actives().size()==5);
        for(size_t j=0;j<original.size();++j) {
            const auto& a=engine.Actives()[j];
            assert(a.H==40 && a.W==200 && std::abs(a.x-original[j].x)<1e-5);
        }
    }
    measuredWidth=95;
    engine.SetMetrics(19,25);
    engine.Tick(4100,480,175);
    bool found=false;
    for(const auto& a:engine.Actives()) if(a.text==L"future") {
        found=true;
        assert(a.W==95 && a.H==19 && a.x==192.5 && a.y+a.H<=175);
    }
    assert(found);
    engine.ResetTo(4100);
    engine.Tick(4200,480,175);
    assert(engine.Actives().size()==1 && engine.Actives()[0].text==L"future");
    engine.Clear();
    engine.Tick(4200,1920,1080);
    assert(engine.Actives().empty());
    std::puts("PASS: 8 round trips, fixed/scrolling/reverse/special, future, seek, clear");
}
