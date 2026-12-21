// GeoSharPlus core: a cache for an expensive step of a native function.
//
// A cache does not change the result of a function. It only makes a later call faster.
// core/AGENTS.md has the rules for a cache.
//
//   static gsp::Cache<Factorization> cache;
//   const auto key = gsp::CacheKey().add(mesh.V).add(mesh.F);
//   const std::shared_ptr<const Factorization> factorization =
//       cache.get_or_make(key, [&] { return factorize(mesh); });
#pragma once

#include <cstddef>
#include <cstdint>
#include <cstring>
#include <exception>
#include <future>
#include <list>
#include <memory>
#include <mutex>
#include <stdexcept>
#include <string>
#include <string_view>
#include <type_traits>
#include <unordered_map>
#include <utility>

#include "gsp/gsp.h"

namespace gsp {

namespace detail {

// The base of each cache. The core keeps a list of all caches, so that the built-in
// function "gsp.clear_caches" can clear them.
class CacheBase {
 public:
  CacheBase(const CacheBase&) = delete;
  CacheBase& operator=(const CacheBase&) = delete;

  // Removes each value from the cache.
  virtual void clear() = 0;

 protected:
  CacheBase() = default;
  virtual ~CacheBase() = default;

  // A cache calls enroll as the last step of its constructor and withdraw as the first
  // step of its destructor. The list thus has only complete caches.
  void enroll();
  void withdraw() noexcept;
};

// Clears all caches of this library. Returns the number of caches.
size_t clear_all_caches();

}  // namespace detail

// The key of one cached value. Add each input that the value depends on. A key keeps a
// copy of the bytes of each input, so two keys are equal only if all bytes are equal.
// The copy and the comparison read each byte one time: the cost of a key is small in
// relation to the step that deserves a cache.
class CacheKey {
 public:
  CacheKey() = default;

  // Adds an array: its dtype, its shape and its elements.
  template <class T>
  CacheKey& add(const ArrayView<T>& values) {
    append_byte(1);
    append_u32(static_cast<uint32_t>(detail::DTypeOf<T>::value));
    append_u64(values.rows);
    append_u64(values.cols);
    append_values(values.data, values.size());
    return *this;
  }

  // Adds one number or one bool.
  template <class T>
    requires(std::is_arithmetic_v<T>)
  CacheKey& add_value(T value) {
    append_byte(2);
    using Value = std::remove_cv_t<T>;
    if constexpr (std::is_same_v<Value, bool>) {
      append_byte(0);
      const uint8_t encoded = value ? 1 : 0;
      append_values(&encoded, 1);
    } else {
      constexpr uint8_t kind = std::is_floating_point_v<Value>
                                   ? 1
                                   : (std::is_signed_v<Value> ? 2 : 3);
      append_byte(kind);
      append_values(&value, 1);
    }
    return *this;
  }

  // Adds a text.
  CacheKey& add_text(std::string_view text) {
    append_byte(3);
    append_u64(text.size());
    append_bytes(text.data(), text.size());
    return *this;
  }

  // The hash of the bytes. Two equal keys have the same hash.
  size_t hash() const noexcept {
    if (!hashed_) {
      hash_ = hash_bytes(bytes_);
      hashed_ = true;
    }
    return hash_;
  }

  friend bool operator==(const CacheKey& a, const CacheKey& b) noexcept {
    return a.bytes_ == b.bytes_;
  }

 private:
  void append_byte(uint8_t value) {
    append_bytes(&value, sizeof(value));
  }

  void append_u32(uint32_t value) {
    append_bytes(&value, sizeof(value));
  }

  void append_u64(uint64_t value) {
    append_bytes(&value, sizeof(value));
  }

  template <class T>
  void append_values(const T* data, size_t count) {
    append_u64(count);
    append_u64(sizeof(T));
    append_bytes(data, count * sizeof(T));
  }

  void append_bytes(const void* data, size_t size) {
    if (size > 0) {
      bytes_.append(static_cast<const char*>(data), size);
      hashed_ = false;
    }
  }

  // Reads 8 bytes in each step. A hash for each byte is too slow for the arrays of a mesh.
  static size_t hash_bytes(std::string_view bytes) noexcept {
    uint64_t hash = 0x9E3779B97F4A7C15ull ^ static_cast<uint64_t>(bytes.size());
    const char* data = bytes.data();
    size_t left = bytes.size();
    while (left >= 8) {
      uint64_t word;
      std::memcpy(&word, data, 8);
      hash = (hash ^ word) * 0xFF51AFD7ED558CCDull;
      hash ^= hash >> 32;
      data += 8;
      left -= 8;
    }
    uint64_t tail = 0;
    if (left > 0) {
      std::memcpy(&tail, data, left);
    }
    hash = (hash ^ tail) * 0xC4CEB9FE1A85EC53ull;
    hash ^= hash >> 29;
    return static_cast<size_t>(hash);
  }

  std::string bytes_;
  // The hash is computed at the first use. A cache computes it before it copies a key, so
  // the keys that a cache keeps never change.
  mutable size_t hash_ = 0;
  mutable bool hashed_ = false;
};

struct CacheKeyHash {
  size_t operator()(const CacheKey& key) const noexcept {
    return key.hash();
  }
};

// A cache for values of the type T. All methods are safe from many threads.
//
// The cache keeps max_entries values. If it is full, it removes the value that was used
// least recently. Declare a cache as a static variable in the function that uses it.
template <class T>
class Cache final : public detail::CacheBase {
 public:
  explicit Cache(size_t max_entries = 4) : max_entries_(max_entries) {
    enroll();
  }

  ~Cache() override {
    withdraw();
  }

  // Returns the value for the key. If the cache does not have the value, the call makes it
  // with factory(). The factory returns a T, a std::shared_ptr<T> or a
  // std::shared_ptr<const T>. It runs outside the lock of the cache.
  //
  // If two threads need the value for one key at the same time, one thread makes it, and
  // the other thread waits for it. An exception from the factory leaves the cache as it
  // was, and each waiting thread gets the exception.
  //
  // Do not change a value after this call returns it: other threads use the same value.
  // Do not call get_or_make with the same key from the factory: that call would wait for
  // itself.
  template <class Factory>
  std::shared_ptr<const T> get_or_make(const CacheKey& key, Factory&& factory) {
    using Value = std::shared_ptr<const T>;
    std::shared_ptr<std::promise<Value>> producer;
    std::shared_ptr<const uint8_t> generation;
    std::shared_future<Value> pending;
    {
      std::lock_guard lock(mutex_);
      const auto found = entries_.find(key);
      if (found != entries_.end()) {
        if (found->second.value) {
          lru_.splice(lru_.begin(), lru_, found->second.position);
          return found->second.value;
        }
        pending = found->second.pending;
      } else {
        producer = std::make_shared<std::promise<Value>>();
        pending = producer->get_future().share();
        generation = std::make_shared<const uint8_t>(uint8_t{0});
        Entry entry;
        entry.pending = pending;
        entry.generation = generation;
        entries_.emplace(key, std::move(entry));
      }
    }
    if (!producer) {
      return pending.get();
    }

    try {
      using FactoryResult = decltype(std::forward<Factory>(factory)());
      static_assert(std::is_same_v<FactoryResult, T> ||
                        std::is_same_v<FactoryResult, std::shared_ptr<T>> ||
                        std::is_same_v<FactoryResult, std::shared_ptr<const T>>,
                    "Cache factory must return T, shared_ptr<T>, or shared_ptr<const T>");
      auto produced = std::forward<Factory>(factory)();
      Value value;
      if constexpr (std::is_same_v<FactoryResult, T>) {
        value = std::make_shared<const T>(std::move(produced));
      } else {
        value = std::move(produced);
      }
      if (!value) {
        throw std::runtime_error("cache factory returned a null pointer");
      }
      {
        std::lock_guard lock(mutex_);
        const auto found = entries_.find(key);
        // The entry is gone if clear() ran while the factory ran. The generation tells this
        // entry from a later entry with the same key.
        if (found != entries_.end() && found->second.generation == generation) {
          if (max_entries_ == 0) {
            entries_.erase(found);
          } else {
            // The list has a pointer to the key in the map. A map keeps the address of
            // each key until it removes the key.
            lru_.push_front(&found->first);
            found->second.value = value;
            found->second.pending = {};
            found->second.position = lru_.begin();
            evict_over_capacity();
          }
        }
      }
      producer->set_value(value);
      return value;
    } catch (...) {
      const std::exception_ptr failure = std::current_exception();
      {
        std::lock_guard lock(mutex_);
        const auto found = entries_.find(key);
        if (found != entries_.end() && found->second.generation == generation &&
            !found->second.value) {
          entries_.erase(found);
        }
      }
      producer->set_exception(failure);
      std::rethrow_exception(failure);
    }
  }

  // The number of values in the cache.
  size_t size() const {
    std::lock_guard lock(mutex_);
    return lru_.size();
  }

  // Removes each value. A thread that got a value before this call keeps its value.
  void clear() override {
    std::lock_guard lock(mutex_);
    lru_.clear();
    entries_.clear();
  }

 private:
  using Value = std::shared_ptr<const T>;
  struct Entry {
    Value value;
    std::shared_future<Value> pending;
    std::shared_ptr<const uint8_t> generation;
    std::list<const CacheKey*>::iterator position;
  };

  void evict_over_capacity() {
    while (lru_.size() > max_entries_) {
      const CacheKey* oldest = lru_.back();
      lru_.pop_back();
      entries_.erase(entries_.find(*oldest));
    }
  }

  const size_t max_entries_;
  mutable std::mutex mutex_;
  // The keys of the complete values. The first key was used most recently.
  std::list<const CacheKey*> lru_;
  std::unordered_map<CacheKey, Entry, CacheKeyHash> entries_;
};

}  // namespace gsp
