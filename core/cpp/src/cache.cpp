// GeoSharPlus core: the list of all caches of the library.
#include "gsp/cache.h"

#include <algorithm>
#include <mutex>
#include <vector>

namespace gsp::detail {
namespace {

struct CacheList {
  std::mutex mutex;
  std::vector<CacheBase*> caches;
};

// A function-local static has no initialization order problem. The first cache makes the
// list in its constructor. The list is thus destroyed after each cache with static
// storage.
CacheList& cache_list() {
  static CacheList instance;
  return instance;
}

}  // namespace

void CacheBase::enroll() {
  CacheList& list = cache_list();
  std::lock_guard lock(list.mutex);
  list.caches.push_back(this);
}

void CacheBase::withdraw() noexcept {
  CacheList& list = cache_list();
  std::lock_guard lock(list.mutex);
  list.caches.erase(std::remove(list.caches.begin(), list.caches.end(), this),
                    list.caches.end());
}

size_t clear_all_caches() {
  CacheList& list = cache_list();
  // The lock keeps each cache of the list alive during its clear().
  std::lock_guard lock(list.mutex);
  for (CacheBase* cache : list.caches) {
    cache->clear();
  }
  return list.caches.size();
}

}  // namespace gsp::detail
