;; Core stack switching (typed continuations): a scheduler resumes coroutines round robin.
(module
  (type $f (func))
  (type $c (cont $f))
  (tag $yield)
  (global $depth (mut i32) (i32.const 0))
  (global $iters (mut i32) (i32.const 0))
  (global $unw (export "unw") (mut i32) (i32.const 0))
  (table $ks 100000 (ref null $c))
  (func $fib (export "fib") (param $n i32) (result i32)
    (if (i32.lt_u (local.get $n) (i32.const 2)) (then (return (local.get $n))))
    (i32.add (call $fib (i32.sub (local.get $n) (i32.const 1)))
             (call $fib (i32.sub (local.get $n) (i32.const 2)))))
  (global $fibn (mut i32) (i32.const 0))
  (global $fibr (mut i32) (i32.const 0))
  (func $fib_body (global.set $fibr (call $fib (global.get $fibn))))
  (func $down (param $d i32) (local $i i32)
    (if (i32.eqz (local.get $d))
      (then
        (loop $l
          (if (i32.lt_u (local.get $i) (global.get $iters))
            (then (suspend $yield) (local.set $i (i32.add (local.get $i) (i32.const 1))) (br $l))))
        (return)))
    (call $down (i32.sub (local.get $d) (i32.const 1))))
  (func $body (call $down (global.get $depth)))
  (func $park (suspend $yield))
  (elem declare func $body $fib_body $park)
  ;; run fib(n) inside a continuation: fast path cost of running on a switched stack
  (func (export "fib_in_cont") (param $n i32) (result i32)
    (global.set $fibn (local.get $n))
    (resume $c (cont.new $c (ref.func $fib_body)))
    (global.get $fibr))
  ;; nthreads coroutines, each at depth d, each yielding `it` times; returns number of switches
  (func (export "pingpong") (param $nthreads i32) (param $d i32) (param $it i32) (result i32)
    (local $i i32) (local $live i32) (local $sw i32) (local $k (ref null $c))
    (global.set $depth (local.get $d)) (global.set $iters (local.get $it))
    (loop $mk
      (table.set $ks (local.get $i) (cont.new $c (ref.func $body)))
      (local.set $i (i32.add (local.get $i) (i32.const 1)))
      (br_if $mk (i32.lt_u (local.get $i) (local.get $nthreads))))
    (local.set $live (local.get $nthreads))
    (block $done
      (loop $round
        (br_if $done (i32.eqz (local.get $live)))
        (local.set $i (i32.const 0))
        (loop $each
          (local.set $k (table.get $ks (local.get $i)))
          (if (ref.is_null (local.get $k)) (then) (else
            (block $on_yield (result (ref $c))
              (resume $c (on $yield $on_yield) (local.get $k))
              (table.set $ks (local.get $i) (ref.null $c))
              (local.set $live (i32.sub (local.get $live) (i32.const 1)))
              (br $on_yield (cont.new $c (ref.func $park))))  ;; placeholder, dropped below
            (local.set $k)
            (if (ref.is_null (table.get $ks (local.get $i))) (then) (else
              (table.set $ks (local.get $i) (local.get $k))
              (local.set $sw (i32.add (local.get $sw) (i32.const 1)))))))
          (local.set $i (i32.add (local.get $i) (i32.const 1)))
          (br_if $each (i32.lt_u (local.get $i) (local.get $nthreads))))
        (br $round)))
    (local.get $sw))
  ;; memory test: create n continuations each parked at depth d (suspended once), keep them in the table
  (func (export "park") (param $n i32) (param $d i32) (local $i i32) (local $k (ref null $c))
    (global.set $depth (local.get $d)) (global.set $iters (i32.const 1))
    (loop $mk
      (block $on_yield (result (ref $c))
        (resume $c (on $yield $on_yield) (cont.new $c (ref.func $body)))
        (unreachable))
      (local.set $k)
      (table.set $ks (local.get $i) (local.get $k))
      (local.set $i (i32.add (local.get $i) (i32.const 1)))
      (br_if $mk (i32.lt_u (local.get $i) (local.get $n)))))
  (func (export "drop_all") (local $i i32)
    (loop $l (table.set $ks (local.get $i) (ref.null $c)) (local.set $i (i32.add (local.get $i) (i32.const 1))) (br_if $l (i32.lt_u (local.get $i) (i32.const 100000)))))
)
